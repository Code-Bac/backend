"""Sandboxed Python execution for the CodeBac runner.

Isolation strategy (defense-in-depth inside a Docker container):

1. **Namespace drop** — uses ``unshare --net --pid --fork --mount-proc`` when
   permitted (so killing PID 1 reaps all descendants including ``setsid()``
   children), falling back to ``unshare --net`` when PID namespace mounting is
   unavailable. Requires ``CAP_SYS_ADMIN`` on Linux; ``SANDBOX_STRICT=1`` fails
   closed if unavailable.
2. **Privilege drop** — ``setpriv --reuid nobody --regid nogroup --clear-groups
   --no-new-privs`` runs student code unprivileged with ``PR_SET_NO_NEW_PRIVS``.
   Under ``SANDBOX_STRICT=1``, refuses to run if UID separation is unavailable.
3. **Resource limits** — prefers ``prlimit`` (avoiding multithreaded ``preexec_fn``
   fork deadlock risk) with fallback to ``resource.setrlimit``: dynamic CPU limit
   (``timeout + 1``), 256 MB address space, 1 MB file writes, 64 open FDs,
   16 child processes, and 0 core dump size.
4. **Isolated interpreter** — ``python -I`` with minimal explicit environment.
5. **Bounded streaming I/O & wall-clock kill** — reads stdout/stderr incrementally
   capping parent RAM to ``MAX_OUTPUT_BYTES`` per stream, kills the process group
   on timeout, and enforces bounded post-kill cleanup timeouts.
"""

from __future__ import annotations

import functools
import logging
import os
import secrets
import shutil
import signal
import subprocess
import tempfile
import threading
import time
from dataclasses import dataclass

logger = logging.getLogger("codebac.runner.sandbox")

MAX_CODE_BYTES = 64 * 1024
MAX_STDIN_BYTES = 16 * 1024
MAX_OUTPUT_BYTES = 64 * 1024
MEMORY_LIMIT_BYTES = 256 * 1024 * 1024
FILE_SIZE_LIMIT_BYTES = 1 * 1024 * 1024
MAX_CHILD_PROCESSES = 16
MAX_OPEN_FILES = 64

PYTHON_BIN = os.environ.get("SANDBOX_PYTHON_BIN", "python3")
STRICT_MODE = os.environ.get("SANDBOX_STRICT", "0") == "1"


def is_strict_mode() -> bool:
    """Evaluate strict mode from current env (with module-level STRICT_MODE fallback)."""
    raw = os.environ.get("SANDBOX_STRICT")
    if raw is not None:
        return raw.strip() == "1"
    return STRICT_MODE


@dataclass
class ExecutionResult:
    success: bool
    execution_status: str  # Success | RuntimeError | TimeLimitExceeded | ExecutionError
    exit_code: int
    stdout: str
    stderr: str
    execution_time_ms: int
    error_details: str | None = None


@functools.lru_cache(maxsize=1)
def _probe_unshare_net() -> bool:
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


@functools.lru_cache(maxsize=1)
def _probe_unshare_pid_net() -> bool:
    if os.name != "posix":
        return False
    try:
        probe = subprocess.run(
            ["unshare", "--net", "--pid", "--fork", "--mount-proc", "--", "true"],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            timeout=5,
        )
        return probe.returncode == 0
    except (OSError, subprocess.SubprocessError):
        return False


def _has_unshare() -> bool:
    """True when ``unshare --net`` is usable (cached at startup)."""
    return _probe_unshare_net()


@functools.lru_cache(maxsize=1)
def _has_prlimit() -> bool:
    return os.name == "posix" and bool(shutil.which("prlimit"))


def check_sandbox_readiness() -> tuple[bool, str | None]:
    """Verify required sandbox primitives when SANDBOX_STRICT=1."""
    if not is_strict_mode():
        return True, None
    if os.name != "posix":
        return False, "strict_mode_requires_posix"
    if not _has_unshare():
        return False, "unshare_unavailable"
    if not hasattr(os, "geteuid") or os.geteuid() != 0:
        return False, "privilege_separation_unavailable"
    return True, None


def _make_child_limits(timeout_seconds: int, strict: bool):
    def _apply() -> None:  # pragma: no cover - runs inside child process
        if os.name != "posix":
            return
        import resource

        def limit(which: int, soft: int, hard: int | None = None) -> None:
            try:
                resource.setrlimit(which, (soft, hard if hard is not None else soft))
            except (ValueError, OSError):
                if strict:
                    raise

        limit(resource.RLIMIT_CPU, timeout_seconds + 1)
        limit(resource.RLIMIT_AS, MEMORY_LIMIT_BYTES)
        limit(resource.RLIMIT_FSIZE, FILE_SIZE_LIMIT_BYTES)
        limit(resource.RLIMIT_NPROC, MAX_CHILD_PROCESSES)
        limit(resource.RLIMIT_NOFILE, MAX_OPEN_FILES)
        limit(resource.RLIMIT_CORE, 0)
        os.setsid()

    return _apply


def _drain_stream_bounded(stream, max_bytes: int, out_buf: bytearray) -> None:
    """Read stream incrementally in small chunks, retaining at most max_bytes in parent RAM."""
    if stream is None:
        return
    try:
        while True:
            chunk = stream.read(8192)
            if not chunk:
                break
            remaining = max_bytes - len(out_buf)
            if remaining > 0:
                out_buf.extend(chunk[:remaining])
    except (OSError, ValueError):
        pass
    finally:
        try:
            stream.close()
        except OSError:
            pass


def _write_stdin_safely(stream, data: bytes) -> None:
    if stream is None:
        return
    try:
        if data:
            stream.write(data)
            stream.flush()
    except (BrokenPipeError, OSError, ValueError):
        pass
    finally:
        try:
            stream.close()
        except OSError:
            pass


def _sanitize_stderr(stderr_text: str, workdir: str, script_path: str) -> str:
    if not stderr_text:
        return ""
    sanitized = stderr_text.replace(script_path, "solution.py")
    sanitized = sanitized.replace(workdir, "<sandbox>")
    return sanitized


def _prepare_runs_base_dir() -> str | None:
    """Create a non-listable (0711) root-owned parent dir on POSIX so `nobody` cannot enumerate sibling runs."""
    if os.name == "posix" and hasattr(os, "geteuid") and os.geteuid() == 0:
        base_dir = os.path.join(tempfile.gettempdir(), "codebac_runs")
        os.makedirs(base_dir, mode=0o711, exist_ok=True)
        os.chmod(base_dir, 0o711)
        return base_dir
    return None


def execute_code(code: str, stdin: str, timeout_seconds: int) -> ExecutionResult:
    """Execute ``code`` in the sandbox and map the outcome to the API contract."""
    started = time.monotonic()

    if len(code.encode("utf-8")) > MAX_CODE_BYTES:
        return ExecutionResult(False, "ExecutionError", -1, "", "", 0, "code exceeds 64 KB limit")
    if len(stdin.encode("utf-8")) > MAX_STDIN_BYTES:
        return ExecutionResult(False, "ExecutionError", -1, "", "", 0, "stdin exceeds 16 KB limit")

    timeout = min(max(int(timeout_seconds or 5), 1), 5)
    strict = is_strict_mode()

    runs_base = _prepare_runs_base_dir()
    with tempfile.TemporaryDirectory(prefix="codebac_run_", dir=runs_base) as workdir:
        script_name = f"s_{secrets.token_hex(8)}.py" if runs_base is not None else "solution.py"
        script_path = os.path.join(workdir, script_name)
        with open(script_path, "w", encoding="utf-8") as f:
            f.write(code)

        # Namespace drop when possible; strict mode fails closed without it.
        prefix: list[str] = []
        if os.name == "posix" and _probe_unshare_pid_net():
            prefix = ["unshare", "--net", "--pid", "--fork", "--mount-proc", "--"]
        elif os.name == "posix" and _has_unshare():
            prefix = ["unshare", "--net", "--"]
        elif strict:
            return ExecutionResult(
                False,
                "ExecutionError",
                -1,
                "",
                "",
                0,
                "sandbox strict mode requires unshare(1); refusing to execute",
            )

        # Apply rlimits via prlimit on Linux to avoid multithreaded preexec_fn hazards.
        use_prlimit = _has_prlimit()
        if use_prlimit:
            prefix += [
                "prlimit",
                f"--cpu={timeout + 1}",
                f"--as={MEMORY_LIMIT_BYTES}",
                f"--fsize={FILE_SIZE_LIMIT_BYTES}",
                f"--nproc={MAX_CHILD_PROCESSES}",
                f"--nofile={MAX_OPEN_FILES}",
                "--core=0",
                "--",
            ]

        # Privilege drop to nobody when the service runs as root; fail closed in strict mode if non-root.
        if os.name == "posix" and hasattr(os, "geteuid"):
            if os.geteuid() == 0:
                # 0711 allows traversal into workdir without listing sibling files; 0644 allows Python to read the randomized script.
                os.chmod(workdir, 0o711)
                os.chmod(script_path, 0o644)
                prefix += [
                    "setpriv",
                    "--reuid",
                    "nobody",
                    "--regid",
                    "nogroup",
                    "--clear-groups",
                    "--no-new-privs",
                    "--",
                ]
            elif strict:
                return ExecutionResult(
                    False,
                    "ExecutionError",
                    -1,
                    "",
                    "",
                    0,
                    "sandbox strict mode requires privilege separation; refusing to execute",
                )

        argv = [*prefix, PYTHON_BIN, "-I", script_path]

        child_env = {
            "PATH": "/usr/bin:/bin:/usr/local/bin",
            "HOME": workdir,
            "PYTHONDONTWRITEBYTECODE": "1",
        }

        popen_kwargs: dict = {
            "stdin": subprocess.PIPE,
            "stdout": subprocess.PIPE,
            "stderr": subprocess.PIPE,
            "cwd": workdir,
            "env": child_env,
        }
        if os.name == "posix":
            if use_prlimit:
                popen_kwargs["start_new_session"] = True
            else:
                popen_kwargs["preexec_fn"] = _make_child_limits(timeout, strict)

        try:
            proc = subprocess.Popen(argv, **popen_kwargs)
        except OSError as exc:
            logger.error("Sandbox spawn failed: %s", exc)
            return ExecutionResult(
                False, "ExecutionError", -1, "", "", 0, "sandbox failed to start execution"
            )

        stdout_buf = bytearray()
        stderr_buf = bytearray()
        stdin_thread = threading.Thread(
            target=_write_stdin_safely,
            args=(proc.stdin, stdin.encode("utf-8")),
            daemon=True,
        )
        stdout_thread = threading.Thread(
            target=_drain_stream_bounded,
            args=(proc.stdout, MAX_OUTPUT_BYTES, stdout_buf),
            daemon=True,
        )
        stderr_thread = threading.Thread(
            target=_drain_stream_bounded,
            args=(proc.stderr, MAX_OUTPUT_BYTES, stderr_buf),
            daemon=True,
        )

        timed_out = False
        try:
            stdin_thread.start()
            stdout_thread.start()
            stderr_thread.start()

            try:
                proc.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                timed_out = True
                _kill_process_group(proc)
                try:
                    proc.wait(timeout=1.0)
                except subprocess.TimeoutExpired:
                    pass
        except OSError as exc:
            logger.error("Sandbox execution I/O error: %s", exc)
            _kill_process_group(proc)
            try:
                proc.wait(timeout=1.0)
            except subprocess.TimeoutExpired:
                pass
            return ExecutionResult(
                False, "ExecutionError", -1, "", "", 0, "sandbox communication failed"
            )
        finally:
            # Close streams and bound thread joins so detached descendants can never hang the runner.
            if timed_out:
                for stream in (proc.stdin, proc.stdout, proc.stderr):
                    if stream is not None:
                        try:
                            stream.close()
                        except OSError:
                            pass
            stdin_thread.join(timeout=1.0)
            stdout_thread.join(timeout=1.0)
            stderr_thread.join(timeout=1.0)

        elapsed_ms = int((time.monotonic() - started) * 1000)
        stdout = _clip(bytes(stdout_buf))
        stderr = _sanitize_stderr(_clip(bytes(stderr_buf)), workdir, script_path)

        if timed_out:
            return ExecutionResult(
                False,
                "TimeLimitExceeded",
                124,
                stdout,
                stderr or f"TimeLimitExceeded: execution exceeded {timeout}.0 seconds.",
                elapsed_ms,
                "Process killed at the wall-clock limit.",
            )

        if proc.returncode == 0:
            return ExecutionResult(True, "Success", 0, stdout, "", elapsed_ms)

        return ExecutionResult(
            False,
            "RuntimeError",
            proc.returncode if proc.returncode is not None else -1,
            stdout,
            stderr,
            elapsed_ms,
            stderr if stderr else None,
        )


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
    # Normalize CRLF -> LF so Windows (dev) and Linux (prod) runners produce
    # byte-identical output for the exercise grader.
    return text.replace("\r\n", "\n")
