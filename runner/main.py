"""CodeBac sandboxed code-runner service.

Contract (consumed by CodeBac.WebApi's CodeRunnerClient — see
src/CodeBac.Application/Interfaces/ICodeRunner.cs):

    POST /run   {language, code, stdin, timeoutSeconds}
             -> {success, executionStatus, exitCode, stdout, stderr,
                 executionTimeMs, errorDetails}

    GET  /health -> {"status": "healthy"}

Hardening:
  * optional shared-secret check via the ``X-Internal-Key`` header when the
    ``RUNNER_INTERNAL_KEY`` environment variable is set (always set it in
    production — Render services are publicly reachable);
  * only ``python`` is accepted (the curriculum teaches Python);
  * concurrency is capped by a semaphore so a flood of submissions cannot
    exhaust the container; excess requests are rejected immediately so the
    API's transport deadline fails fast.
"""

from __future__ import annotations

import asyncio
import os

from fastapi import FastAPI, Header, HTTPException
from pydantic import BaseModel, Field, field_validator

from sandbox import ExecutionResult, execute_code

MAX_CONCURRENT_RUNS = int(os.environ.get("RUNNER_MAX_CONCURRENT", "2"))

INTERNAL_KEY = os.environ.get("RUNNER_INTERNAL_KEY")

app = FastAPI(title="CodeBac Runner", docs_url=None, redoc_url=None)
_run_semaphore = asyncio.Semaphore(MAX_CONCURRENT_RUNS)


class RunRequest(BaseModel):
    language: str
    code: str
    stdin: str | None = None
    timeout_seconds: int = Field(default=5, alias="timeoutSeconds")

    model_config = {"populate_by_name": True}

    @field_validator("language")
    @classmethod
    def _python_only(cls, value: str) -> str:
        if value.strip().lower() != "python":
            raise ValueError(f"language '{value}' is not supported; only 'python'")
        return value.strip().lower()


class RunResponse(BaseModel):
    success: bool
    executionStatus: str
    exitCode: int
    stdout: str
    stderr: str
    executionTimeMs: int
    errorDetails: str | None = None

    @classmethod
    def from_result(cls, result: ExecutionResult) -> "RunResponse":
        return cls(
            success=result.success,
            executionStatus=result.execution_status,
            exitCode=result.exit_code,
            stdout=result.stdout,
            stderr=result.stderr,
            executionTimeMs=result.execution_time_ms,
            errorDetails=result.error_details,
        )


def _check_internal_key(x_internal_key: str | None) -> None:
    if INTERNAL_KEY and x_internal_key != INTERNAL_KEY:
        raise HTTPException(status_code=401, detail="invalid or missing X-Internal-Key")


@app.get("/health")
async def health() -> dict:
    return {"status": "healthy"}


@app.post("/run")
async def run(request: RunRequest, x_internal_key: str | None = Header(default=None)) -> RunResponse:
    _check_internal_key(x_internal_key)

    if _run_semaphore.locked():
        raise HTTPException(
            status_code=429,
            detail="runner at capacity; retry shortly",
        )

    async with _run_semaphore:
        # The sandbox call is blocking (subprocess) — keep the event loop responsive.
        result = await asyncio.to_thread(
            execute_code, request.code, request.stdin or "", request.timeout_seconds
        )

    return RunResponse.from_result(result)
