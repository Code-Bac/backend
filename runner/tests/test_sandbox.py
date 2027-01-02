"""Tests for the CodeBac sandboxed runner (sandbox.py + main.py).

Runs on any OS. POSIX-only isolation layers (unshare/rlimits) are skipped
automatically on Windows; the wall-clock kill and contract mapping are tested
everywhere because they are the runner's core guarantees.
"""

from __future__ import annotations

import os
import sys

import pytest

# Point the sandbox at the interpreter running these tests before importing it.
os.environ.setdefault("SANDBOX_PYTHON_BIN", sys.executable)

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from fastapi.testclient import TestClient  # noqa: E402

import main as runner_main  # noqa: E402
from sandbox import MAX_OUTPUT_BYTES, STRICT_MODE, _has_unshare, execute_code  # noqa: E402


@pytest.fixture()
def client() -> TestClient:
    runner_main.INTERNAL_KEY = None
    runner_main.ALLOW_UNAUTHENTICATED = True  # explicit dev opt-in for contract tests
    return TestClient(runner_main.app)


def run_body(code: str, **overrides) -> dict:
    body = {"language": "python", "code": code, "timeoutSeconds": 5}
    body.update(overrides)
    return body


# ── Contract mapping (sandbox.execute_code) ─────────────────────────

def test_execute_success_maps_to_contract():
    result = execute_code("print(1 + 1)", "", 5)
    assert (result.success, result.execution_status, result.exit_code) == (True, "Success", 0)
    assert result.stdout == "2\n"
    assert result.stderr == ""
    assert result.execution_time_ms >= 0


def test_execute_stdin_is_forwarded():
    result = execute_code(
        "a, b = map(int, input().split())\nprint(a + b)", "3 4\n", 5)
    assert result.success
    assert result.stdout.strip() == "7"


def test_execute_timeout_maps_to_124():
    result = execute_code("while True:\n    pass", "", 1)
    assert result.success is False
    assert result.execution_status == "TimeLimitExceeded"
    assert result.exit_code == 124
    assert "TimeLimitExceeded" in result.stderr


def test_execute_runtime_error_maps_to_runtime_error():
    result = execute_code("raise ValueError('boom')", "", 5)
    assert result.success is False
    assert result.execution_status == "RuntimeError"
    assert result.exit_code != 0
    assert "ValueError" in result.stderr and "boom" in result.stderr


def test_execute_syntax_error_is_runtime_error():
    result = execute_code("def broken(:\n    pass", "", 5)
    assert result.success is False
    assert result.execution_status == "RuntimeError"
    assert "SyntaxError" in result.stderr


def test_execute_output_is_truncated():
    result = execute_code(f"print('A' * {MAX_OUTPUT_BYTES * 4})", "", 5)
    assert result.success
    assert len(result.stdout) == MAX_OUTPUT_BYTES


def test_execute_rejects_oversized_code():
    result = execute_code("#" * (64 * 1024 + 1), "", 5)
    assert result.execution_status == "ExecutionError"
    assert "64 KB" in (result.error_details or "")


def test_execute_rejects_oversized_stdin():
    result = execute_code("print('hi')", "x" * (16 * 1024 + 1), 5)
    assert result.execution_status == "ExecutionError"
    assert "16 KB" in (result.error_details or "")


def test_execute_timeout_clamped_to_range():
    # Clamped down from 9999 to 5 — an infinite loop still terminates quickly.
    result = execute_code("while True:\n    pass", "", 9999)
    assert result.execution_status == "TimeLimitExceeded"


# ── FastAPI surface ──────────────────────────────────────────────────

def test_health(client: TestClient):
    response = client.get("/health")
    assert response.status_code == 200
    assert response.json() == {"status": "healthy"}


def test_run_endpoint_returns_contract_shape(client: TestClient):
    response = client.post("/run", json=run_body("print('hello')"))
    assert response.status_code == 200
    body = response.json()
    assert set(body) == {
        "success", "executionStatus", "exitCode", "stdout",
        "stderr", "executionTimeMs", "errorDetails",
    }
    assert body["success"] is True
    assert body["executionStatus"] == "Success"
    assert body["stdout"] == "hello\n"


def test_run_endpoint_rejects_non_python(client: TestClient):
    response = client.post("/run", json=run_body("print(1)", language="javascript"))
    assert response.status_code == 422


def test_run_endpoint_stdin_flow(client: TestClient):
    response = client.post(
        "/run",
        json=run_body("name = input()\nprint(f'hi {name}')", stdin="codebac"))
    assert response.status_code == 200
    assert response.json()["stdout"] == "hi codebac\n"


def test_internal_key_enforced_when_configured(client: TestClient):
    runner_main.INTERNAL_KEY = "secret-key"
    runner_main.ALLOW_UNAUTHENTICATED = False

    no_key = client.post("/run", json=run_body("print(1)"))
    wrong = client.post("/run", json=run_body("print(1)"),
                        headers={"X-Internal-Key": "nope"})
    right = client.post("/run", json=run_body("print(1)"),
                        headers={"X-Internal-Key": "secret-key"})

    assert no_key.status_code == 401
    assert wrong.status_code == 401
    assert right.status_code == 200


def test_fail_closed_when_internal_key_unset_and_unauth_not_allowed():
    runner_main.INTERNAL_KEY = None
    runner_main.ALLOW_UNAUTHENTICATED = False
    c = TestClient(runner_main.app)
    resp = c.post("/run", json=run_body("print(1)"))
    assert resp.status_code == 401


def test_openapi_and_docs_disabled(client: TestClient):
    assert client.get("/openapi.json").status_code == 404
    assert client.get("/docs").status_code == 404
    assert client.get("/redoc").status_code == 404


def test_oversized_body_rejected_with_413_before_parsing(client: TestClient):
    huge = "x" * (runner_main.MAX_REQUEST_BODY_BYTES + 1024)
    resp = client.post("/run", content=huge, headers={"Content-Type": "application/json"})
    assert resp.status_code == 413


def test_unauthenticated_oversized_body_rejected_with_401_first():
    runner_main.INTERNAL_KEY = "a" * 32
    runner_main.ALLOW_UNAUTHENTICATED = False
    c = TestClient(runner_main.app)
    huge = "x" * (runner_main.MAX_REQUEST_BODY_BYTES + 1024)
    resp = c.post("/run", content=huge, headers={"Content-Type": "application/json"})
    assert resp.status_code == 401


def test_timeout_zero_rejected_by_validation(client: TestClient):
    resp = client.post("/run", json=run_body("print(1)", timeoutSeconds=0))
    assert resp.status_code == 422


def test_stderr_sanitizes_sandbox_workdir_path():
    result = execute_code("raise RuntimeError('boom')", "", 5)
    assert result.execution_status == "RuntimeError"
    assert "codebac_run_" not in result.stderr
    assert "solution.py" in result.stderr


def test_health_returns_503_when_strict_prerequisites_unmet(client: TestClient, monkeypatch):
    monkeypatch.setattr(runner_main, "check_sandbox_readiness", lambda: (False, "unshare_unavailable"))
    resp = client.get("/health")
    assert resp.status_code == 503
    assert resp.json()["status"] == "unhealthy"


def test_capacity_rejection_when_semaphore_full(client: TestClient, monkeypatch):
    # Both slots busy → immediate 429 instead of queueing past the API's deadline.
    monkeypatch.setattr(runner_main._run_semaphore, "locked", lambda: True)
    response = client.post("/run", json=run_body("print(1)"))
    assert response.status_code == 429


# ── POSIX-only isolation layers ──────────────────────────────────────

@pytest.mark.skipif(os.name != "posix", reason="rlimits are POSIX-only")
def test_memory_limit_kills_fork_bomb_style_allocation():
    # RLIMIT_AS = 256 MB: a runaway allocation dies instead of taking the host.
    result = execute_code(
        "x = []\nwhile True:\n    x.append(b'A' * 1024 * 1024)", "", 5)
    assert result.success is False
    assert result.execution_status in {"RuntimeError", "ExecutionError"}


@pytest.mark.skipif(
    os.name != "posix" or (not STRICT_MODE and not _has_unshare()),
    reason="unshare --net requires CAP_SYS_ADMIN on POSIX (set SANDBOX_STRICT=1 to require it)",
)
def test_sandbox_blocks_network_egress():
    # Inside unshare --net, student code has no external network routes.
    code = (
        "import socket\n"
        "s = socket.create_connection(('1.1.1.1', 53), timeout=2)\n"
        "s.close()\n"
        "print('CONNECTED')\n"
    )
    result = execute_code(code, "", 5)
    assert result.success is False
    assert "CONNECTED" not in result.stdout
    assert result.execution_status == "RuntimeError"
    assert "Network is unreachable" in result.stderr or "OSError" in result.stderr
