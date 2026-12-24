"""Sandboxed Python execution for the CodeBac runner.

Isolation strategy (defense-grade, feasible inside a plain Docker container):

1. **Network namespace drop** — the student process is spawned through
   ``unshare --net`` so it has no network interfaces at all. Requires the
   container to run as root (Render's default) so it may create the namespace;
   the *student* process itself drops to ``nobody`` before executing.
2. **Privilege drop** — ``setpriv --reuid nobody --regid nogroup --clear-groups``
   runs the code as an unprivileged user.
3. **Resource limits** — applied in the child via ``resource.setrlimit`` in
   ``preexec_fn``: CPU seconds (= requested timeout), 256 MB address space,
   1 MB file writes, and a cap on child processes.
4. **Isolated interpreter** — ``python -I`` ignores site-packages, user paths
   and environment variable manipulation; an empty environment is passed.
5. **Wall-clock kill** — the whole process *group* is killed on timeout so
   grandchildren die too.

On hosts where ``unshare`` is unavailable (e.g. Windows development), the
fallback keeps resource limits and the unprivileged drop where possible but
skips the namespace drop; ``SANDBOX_STRICT=1`` makes it fail closed instead.
"""

from __future__ import annotations

import os
import signal
import subprocess
import tempfile
import time
from dataclasses import dataclass

MAX_CODE_BYTES = 64 * 1024
MAX_STDIN_BYTES = 16 * 1024
MAX_OUTPUT_BYTES = 64 * 1024
MEMORY_LIMIT_BYTES = 256 * 1024 * 1024
FILE_SIZE_LIMIT_BYTES = 1 * 1024 * 1024
MAX_CHILD_PROCESSES = 32

PYTHON_BIN = os.environ.get("SANDBOX_PYTHON_BIN", "python3")
STRICT_MODE = os.environ.get("SANDBOX_STRICT", "0") == "1"


@dataclass
class ExecutionResult:
    success: bool
    execution_status: str  # Success | RuntimeError | TimeLimitExceeded | ExecutionError
    exit_code: int
    stdout: str
    stderr: str
    execution_time_ms: int
    error_details: str | None = None


def _has_unshare() -> bool:
    """True when ``unshare --net`` is usable (Linux + util-linux installed)."""
    if os.name != "posix":
        return False
    try:
        probe = subprocess.run(
            ["unshare", "--net", "--", "true"],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            timeout=5,
        )
        return probe.returncode == 0
    except (OSError, subprocess.SubprocessError):
        return False


def _child_limits() -> None:  # pragma: no cover - runs inside the child process
    """Pre-exec hook: rlimits for the student process (POSIX only)."""
    if os.name != "posix":
        return
    import resource

    def limit(which, soft, hard=None):
        try:
            resource.setrlimit(which, (soft, hard if hard is not None else soft))
        except (ValueError, OSError):
            pass

    limit(resource.RLIMIT_CPU, 6)  # ≥ max wall timeout (5s); wall clock is the real guard
    limit(resource.RLIMIT_AS, MEMORY_LIMIT_BYTES)
    limit(resource.RLIMIT_FSIZE, FILE_SIZE_LIMIT_BYTES)
    limit(resource.RLIMIT_NPROC, MAX_CHILD_PROCESSES)
    limit(resource.RLIMIT_CORE, 0)
    # Start a new session so we can kill the entire process group on timeout.
    os.setsid()


def execute_code(code: str, stdin: str, timeout_seconds: int) -> ExecutionResult:
    """Execute ``code`` in the sandbox and map the outcome to the API contract."""
    started = time.monotonic()

    if len(code.encode("utf-8")) > MAX_CODE_BYTES:
        return ExecutionResult(False, "ExecutionError", -1, "", "", 0, "code exceeds 64 KB limit")
    if len(stdin.encode("utf-8")) > MAX_STDIN_BYTES:
        return ExecutionResult(False, "ExecutionError", -1, "", "", 0, "stdin exceeds 16 KB limit")

    timeout = min(max(int(timeout_seconds or 5), 1), 5)

    with tempfile.TemporaryDirectory(prefix="codebac_run_") as workdir:
        script_path = os.path.join(workdir, "solution.py")
        with open(script_path, "w", encoding="utf-8") as f:
            f.write(code)

        # Namespace drop when possible; strict mode fails closed without it.
        prefix: list[str] = []
        if os.name == "posix" and _has_unshare():
            prefix = ["unshare", "--net"]
        elif STRICT_MODE:
            return ExecutionResult(
                False, "ExecutionError", -1, "", "", 0,
                "sandbox strict mode requires unshare(1); refusing to execute",
            )

        # Privilege drop to nobody when the service runs as root.
        # TemporaryDirectory defaults to 0700 owned by root, so expose read/traverse
        # (non-writable) permissions for nobody to read solution.py.
        if os.name == "posix" and hasattr(os, "geteuid") and os.geteuid() == 0:
            os.chmod(workdir, 0o755)
            os.chmod(script_path, 0o644)
            prefix += ["setpriv", "--reuid", "nobody", "--regid", "nogroup", "--clear-groups"]

        argv = [*prefix, PYTHON_BIN, "-I", script_path]

        child_env = {"PATH": "/usr/bin:/bin:/usr/local/bin", "HOME": workdir,
                     "PYTHONDONTWRITEBYTECODE": "1"}

        try:
            proc = subprocess.Popen(
                argv,
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                cwd=workdir,
                env=child_env,
                preexec_fn=_child_limits if os.name == "posix" else None,
            )
        except OSError as exc:
            return ExecutionResult(False, "ExecutionError", -1, "", "", 0, f"spawn failed: {exc}")

        timed_out = False
        try:
            stdout_bytes, stderr_bytes = proc.communicate(
                input=stdin.encode("utf-8"), timeout=timeout)
        except subprocess.TimeoutExpired:
            timed_out = True
            _kill_process_group(proc)
            stdout_bytes, stderr_bytes = proc.communicate()
        except OSError as exc:
            _kill_process_group(proc)
            proc.communicate()
            return ExecutionResult(False, "ExecutionError", -1, "", "", 0, f"communication failed: {exc}")

        elapsed_ms = int((time.monotonic() - started) * 1000)
        stdout = _clip(stdout_bytes)
        stderr = _clip(stderr_bytes)

        if timed_out:
            return ExecutionResult(
                False, "TimeLimitExceeded", 124, stdout,
                stderr or f"TimeLimitExceeded: execution exceeded {timeout}.0 seconds.",
                elapsed_ms, "Process killed at the wall-clock limit.")

        if proc.returncode == 0:
            return ExecutionResult(True, "Success", 0, stdout, "", elapsed_ms)

        return ExecutionResult(
            False, "RuntimeError", proc.returncode, stdout, stderr, elapsed_ms,
            stderr if stderr else None)


def _kill_process_group(proc: subprocess.Popen) -> None:
    """Kill the child and every descendant (the child leads its own session)."""
    try:
        if os.name == "posix":
            os.killpg(proc.pid, signal.SIGKILL)
        else:
            proc.kill()
    except (ProcessLookupError, PermissionError, OSError):
        try:
            proc.kill()
        except OSError:
            pass


def _clip(raw: bytes | None) -> str:
    if not raw:
        return ""
    text = raw[:MAX_OUTPUT_BYTES].decode("utf-8", errors="replace")
    # Normalize CRLF → LF so Windows (dev) and Linux (prod) runners produce
    # byte-identical output for the exercise grader.
    return text.replace("\r\n", "\n")
