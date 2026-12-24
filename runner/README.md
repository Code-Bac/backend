# CodeBac Runner

Sandboxed Python execution service for the CodeBac backend (Task BE-08, production
path). Implements the `POST /run` contract consumed by `CodeRunnerClient` — see
`src/CodeBac.Application/Interfaces/ICodeRunner.cs` for the wire shapes.

## Why a separate service

`CodeRunnerClient` refuses the in-process local execution path outside Development —
running student code on the API host is a remote-code-execution vector (ADR-007 /
security audit). In production `Runner__BaseUrl` **must** point at this service.

## Isolation layers

| Layer | Mechanism |
|---|---|
| Network | `unshare --net` — the student process gets no network interfaces |
| Privileges | `setpriv --reuid nobody` — student code runs unprivileged |
| CPU | `RLIMIT_CPU` = requested timeout; wall-clock kill of the whole process group |
| Memory | `RLIMIT_AS` = 256 MB |
| Disk | `RLIMIT_FSIZE` = 1 MB; per-run temp dir deleted afterwards |
| Interpreter | `python -I` — no site-packages, no user paths, empty environment |
| Throughput | semaphore (default 2 concurrent runs); excess requests rejected with 429 |
| Auth | `X-Internal-Key` header validated against `RUNNER_INTERNAL_KEY` when set |

`SANDBOX_STRICT=1` fails closed when `unshare` is unavailable (recommended in
production so a misconfigured host can never silently run unsandboxed).

## Run locally (Linux/WSL)

```bash
cd runner
pip install -r requirements.txt
RUNNER_INTERNAL_KEY=dev-key uvicorn main:app --port 8100

curl -s http://localhost:8100/run -H "Content-Type: application/json" \
  -H "X-Internal-Key: dev-key" \
  -d '{"language":"python","code":"print(1+1)","timeoutSeconds":5}'
```

On Windows the namespace/privilege layers are unavailable (resource limits still
apply via the wall-clock kill); `SANDBOX_STRICT` stays off for local dev only.

## Deploy

Included in the repo blueprint: `render.yaml` defines the `codebac-runner` service
(same image, `frankfurt` region, `/health` probe). Set `RUNNER_INTERNAL_KEY` in its
dashboard and the same value as `Runner__InternalKey` on the API service.

## Tests

```bash
cd runner
python -m pytest tests/ -v
```

## Sandbox No-Egress Evidence (F3 · Security Hardening)

Verified on **2026-12-24** inside the production Linux image (`runner/Dockerfile`, `python:3.12-slim`) with `SANDBOX_STRICT=1` (`unshare --net` + `setpriv --reuid nobody --regid nogroup --clear-groups`):

```bash
docker build -t codebac-runner-sec-test -f runner/Dockerfile runner
docker run --rm --cap-add=SYS_ADMIN -e SANDBOX_STRICT=1 \
  -v "$(pwd)/runner/tests:/app/tests:ro" \
  codebac-runner-sec-test python -m pytest /app/tests -v
```

Observed results:
- `17 passed in 6.68s` (including POSIX-only `test_memory_limit_kills_fork_bomb_style_allocation` and `test_sandbox_blocks_network_egress`).
- Direct outbound TCP probe (`socket.create_connection(("1.1.1.1", 53), timeout=2)`) executed through `sandbox.execute_code(...)`:

```text
ExecutionResult(
  success=False,
  execution_status='RuntimeError',
  exit_code=1,
  stdout='',
  stderr='... OSError: [Errno 101] Network is unreachable\n',
  execution_time_ms=24
)
```

Workdir permissions are hardened (`0o755` directory / `0o644` script owned by `root`) so the dropped `nobody` process can read `solution.py` without write access to the script or directory.
