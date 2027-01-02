"""CodeBac sandboxed code-runner service.

Contract (consumed by CodeBac.WebApi's CodeRunnerClient — see
src/CodeBac.Application/Interfaces/ICodeRunner.cs):

    POST /run   {language, code, stdin, timeoutSeconds}
             -> {success, executionStatus, exitCode, stdout, stderr,
                 executionTimeMs, errorDetails}

    GET  /health -> {"status": "healthy"} (or 503 if SANDBOX_STRICT=1 checks fail)

Hardening:
  * Fail-closed shared-secret auth via ``X-Internal-Key`` (constant-time comparison).
    Unauthenticated mode is only allowed in non-production, non-strict local dev
    when ``RUNNER_ALLOW_UNAUTHENTICATED=1`` is explicitly set;
  * Pre-parse ASGI guard enforcing auth and a 128 KB raw HTTP body cap before JSON parsing;
  * OpenAPI/docs/redoc endpoints disabled;
  * Only ``python`` is accepted;
  * Concurrency capped by a semaphore so floods fail fast with 429.
"""

from __future__ import annotations

import asyncio
import hmac
import logging
import os
from contextlib import asynccontextmanager

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse
from pydantic import BaseModel, Field, field_validator

from sandbox import (
    ExecutionResult,
    check_sandbox_readiness,
    execute_code,
    is_strict_mode,
)

logger = logging.getLogger("codebac.runner")

MAX_CONCURRENT_RUNS = max(1, int(os.environ.get("RUNNER_MAX_CONCURRENT", "2")))
MAX_REQUEST_BODY_BYTES = 128 * 1024
MIN_INTERNAL_KEY_LENGTH = 32

INTERNAL_KEY: str | None = (os.environ.get("RUNNER_INTERNAL_KEY") or "").strip() or None
ALLOW_UNAUTHENTICATED: bool = os.environ.get("RUNNER_ALLOW_UNAUTHENTICATED", "0").strip() == "1"


def _is_production() -> bool:
    return (
        os.environ.get("RENDER", "").strip().lower() == "true"
        or os.environ.get("ENVIRONMENT", "").strip().lower() == "production"
    )


def _is_unauthenticated_permitted() -> bool:
    return bool(ALLOW_UNAUTHENTICATED and not _is_production() and not is_strict_mode())


def _validate_startup_config() -> None:
    """Fail fast on startup in production/strict mode if auth secret is missing or weak."""
    if _is_production() or is_strict_mode():
        if not INTERNAL_KEY or len(INTERNAL_KEY) < MIN_INTERNAL_KEY_LENGTH:
            raise RuntimeError(
                f"RUNNER_INTERNAL_KEY must be set (>= {MIN_INTERNAL_KEY_LENGTH} characters) "
                "when running in production or SANDBOX_STRICT=1."
            )
    elif not INTERNAL_KEY and not ALLOW_UNAUTHENTICATED:
        logger.warning(
            "RUNNER_INTERNAL_KEY is unset and RUNNER_ALLOW_UNAUTHENTICATED!=1; "
            "/run requests will fail closed with 401."
        )


def _is_authorized(x_internal_key: str | None) -> bool:
    if not INTERNAL_KEY:
        return _is_unauthenticated_permitted()
    if not x_internal_key:
        return False
    try:
        provided = x_internal_key.encode("utf-8")
        expected = INTERNAL_KEY.encode("utf-8")
    except UnicodeEncodeError:
        return False
    return hmac.compare_digest(provided, expected)


@asynccontextmanager
async def lifespan(_app: FastAPI):
    _validate_startup_config()
    ready, reason = check_sandbox_readiness()
    if not ready:
        logger.error("Runner sandbox readiness check failed: %s", reason)
    yield


app = FastAPI(
    title="CodeBac Runner",
    docs_url=None,
    redoc_url=None,
    openapi_url=None,
    lifespan=lifespan,
)
_run_semaphore = asyncio.Semaphore(MAX_CONCURRENT_RUNS)


@app.middleware("http")
async def auth_and_body_limit_middleware(request: Request, call_next):
    """Reject unauthorized or oversized /run requests before JSON buffering/parsing."""
    if request.url.path == "/run":
        if not _is_authorized(request.headers.get("X-Internal-Key")):
            return JSONResponse(
                status_code=401,
                content={"detail": "invalid or missing X-Internal-Key"},
            )

        content_length = request.headers.get("content-length")
        if content_length is not None:
            try:
                parsed_len = int(content_length)
            except ValueError:
                return JSONResponse(
                    status_code=400,
                    content={"detail": "invalid Content-Length header"},
                )
            if parsed_len < 0 or parsed_len > MAX_REQUEST_BODY_BYTES:
                return JSONResponse(
                    status_code=413,
                    content={"detail": "request body exceeds 128 KB limit"},
                )

        chunks = bytearray()
        async for chunk in request.stream():
            chunks.extend(chunk)
            if len(chunks) > MAX_REQUEST_BODY_BYTES:
                return JSONResponse(
                    status_code=413,
                    content={"detail": "request body exceeds 128 KB limit"},
                )
        request._body = bytes(chunks)

    return await call_next(request)


class RunRequest(BaseModel):
    language: str = Field(max_length=32)
    code: str = Field(max_length=65536)
    stdin: str | None = Field(default=None, max_length=16384)
    timeout_seconds: int = Field(default=5, ge=1, le=5, alias="timeoutSeconds")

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


@app.get("/health")
async def health():
    ready, reason = check_sandbox_readiness()
    if not ready:
        return JSONResponse(
            status_code=503,
            content={"status": "unhealthy", "reason": reason or "sandbox_not_ready"},
        )
    return {"status": "healthy"}


@app.post("/run")
async def run(request: RunRequest) -> RunResponse:
    if _run_semaphore.locked():
        return JSONResponse(
            status_code=429,
            content={"detail": "runner at capacity; retry shortly"},
        )

    async with _run_semaphore:
        # The sandbox call is blocking (subprocess) — keep the event loop responsive.
        result = await asyncio.to_thread(
            execute_code, request.code, request.stdin or "", request.timeout_seconds
        )

    return RunResponse.from_result(result)
