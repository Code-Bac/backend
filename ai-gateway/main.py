"""CodeBac AI Gateway Adapter (FastAPI).

Unifies the AI team's standalone FastAPI microservices behind one internal contract
and fail-closed shared-secret boundary consumed by CodeBac.Backend's AiServiceClient:

    GET  /health                     -> liveness (no auth)
    GET  /internal/health            -> upstream readiness summary
    POST /tutor/ask                  -> codebac-ai-newwww tutor_service.py (:8000)
    GET  /lessons                    -> codebac-ai-newwww tutor_service.py (:8000)
    POST /internal/code-review       -> codebac-ai-newwww review_service.py (:8001)
    POST /internal/hint              -> Socratic hint via review_service.py (:8001)
    POST /internal/generate-questions -> question-generation API (auto-batched <=3/req)
    POST /internal/summarize-pdf     -> summary_AI main.py (:8002)
"""

from __future__ import annotations

import asyncio
import hmac
import logging
import re
import time
import uuid
from contextlib import asynccontextmanager
from typing import Any, Literal

import httpx
from fastapi import Depends, FastAPI, Header, HTTPException, Request
from fastapi.responses import JSONResponse
from pydantic import BaseModel, ConfigDict, Field, field_validator

from config import (
    MIN_INTERNAL_KEY_LENGTH,
    GatewaySettings,
    load_settings,
    sanitize_url_for_log,
)
from qgen_llm import MAX_CONTEXT_CHARS, generate_questions_via_llm
from translators import (
    build_hint_upstream_payload,
    build_review_upstream_payload,
    build_summary_upstream_payload,
    build_tutor_upstream_payload,
    extract_upstream_error_detail,
    plan_question_batches,
    translate_generated_questions,
    translate_hint_response,
    translate_lessons_response,
    translate_review_response,
    translate_summary_response,
    translate_tutor_response,
)

logging.basicConfig(level=logging.INFO)
logger = logging.getLogger("ai_gateway")

# Mirror summary_AI's strict textbook PDF allowlist; never let arbitrary filenames reach upstream.
DEFAULT_PDF_FILE = "ICT_AR__Sec1_Tr1.pdf"
ALLOWED_PDFS = frozenset(
    {
        "ICT_AR__Sec1_Tr1.pdf",
        "Programming-ArtificialIntelligence-Ar-EB-part1_compressed.pdf",
        "Programming-ArtificialIntelligence-Ar-EB-part2_compressed.pdf",
    }
)
MAX_SUMMARY_PAGE_SPAN = 50
_CORRELATION_ID_RE = re.compile(r"^[A-Za-z0-9._-]{1,64}$")


class CamelModel(BaseModel):
    model_config = ConfigDict(populate_by_name=True)


class HistoryMessage(CamelModel):
    role: str = Field(max_length=32)
    content: str = Field(max_length=4000)


class TutorAskRequest(CamelModel):
    message: str = Field(min_length=1, max_length=4000)
    history: list[HistoryMessage] = Field(default_factory=list, max_length=20)
    weak_topics: list[str] = Field(default_factory=list, max_length=20, alias="weakTopics")
    lesson_id: str | None = Field(default=None, max_length=128, alias="lessonId")
    lesson_name: str | None = Field(default=None, max_length=256, alias="lessonName")
    selected_text: str | None = Field(default=None, max_length=2000, alias="selectedText")
    language: str = Field(default="ar", max_length=16)
    mode: str = Field(default="tutor", max_length=32)
    allow_full_solution: bool = Field(default=False, alias="allowFullSolution")

    @field_validator("message")
    @classmethod
    def _non_blank_message(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("message must not be blank")
        return value


class CodeReviewRequest(CamelModel):
    exercise_statement: str | None = Field(default=None, max_length=8000, alias="exerciseStatement")
    language: str = Field(default="python", max_length=32)
    source_code: str = Field(max_length=65536, alias="sourceCode")
    reply_language: str = Field(default="ar", max_length=16, alias="replyLanguage")
    test_results: list[dict[str, Any]] = Field(default_factory=list, max_length=50, alias="testResults")

    @field_validator("source_code")
    @classmethod
    def _non_blank_source_code(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("sourceCode must not be blank")
        return value


class HintRequest(CamelModel):
    exercise_statement: str = Field(max_length=8000, alias="exerciseStatement")
    source_code: str | None = Field(default=None, max_length=65536, alias="sourceCode")
    hint_number: int = Field(default=1, ge=1, le=5, alias="hintNumber")
    language: str = Field(default="python", max_length=32)
    reply_language: str = Field(default="ar", max_length=16, alias="replyLanguage")

    @field_validator("exercise_statement")
    @classmethod
    def _non_blank_statement(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("exerciseStatement must not be blank")
        return value


class GenerateQuestionsRequest(CamelModel):
    lesson_id: str | None = Field(default=None, max_length=128, alias="lessonId")
    context: str = Field(min_length=50, max_length=20000)
    count: int = Field(default=3, ge=1, le=20)
    mcq_count: int | None = Field(default=None, ge=0, le=20, alias="mcqCount")
    true_false_count: int | None = Field(default=None, ge=0, le=20, alias="trueFalseCount")
    difficulty: Literal["Easy", "Medium", "Hard"] | None = None

    @field_validator("context")
    @classmethod
    def _non_blank_context(cls, value: str) -> str:
        if len(value.strip()) < 50:
            raise ValueError("context must contain at least 50 non-whitespace characters")
        return value

    @field_validator("difficulty", mode="before")
    @classmethod
    def _normalize_difficulty(cls, value: Any) -> Any:
        if value is None:
            return None
        if isinstance(value, str):
            cleaned = value.strip()
            if not cleaned:
                return None
            mapping = {"easy": "Easy", "medium": "Medium", "hard": "Hard"}
            return mapping.get(cleaned.lower(), cleaned)
        return value


class SummarizePdfRequest(CamelModel):
    subject: str | None = Field(default=None, max_length=256)
    unit: str = Field(min_length=1, max_length=256)
    lesson_title: str = Field(min_length=1, max_length=256, alias="lessonTitle")
    start_page: int = Field(ge=1, le=2000, alias="startPage")
    end_page: int = Field(ge=1, le=2000, alias="endPage")
    pdf_file: str | None = Field(default=None, max_length=256, alias="pdfFile")

    @field_validator("unit", "lesson_title")
    @classmethod
    def _non_blank_required(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("value must not be blank")
        return value

    @field_validator("pdf_file")
    @classmethod
    def _safe_pdf_filename(cls, value: str | None) -> str | None:
        if value is None:
            return None
        cleaned = value.strip()
        if not cleaned:
            return None
        if "/" in cleaned or "\\" in cleaned or ".." in cleaned or ":" in cleaned or "\x00" in cleaned:
            raise ValueError("pdfFile must be a plain filename without path separators, drive letters, null bytes, or traversal")
        return cleaned


def _service_unavailable(code: str, message: str) -> HTTPException:
    return HTTPException(status_code=503, detail={"code": code, "message": message})


def create_app(
    settings: GatewaySettings | None = None,
    transport: httpx.AsyncBaseTransport | None = None,
) -> FastAPI:
    cfg = settings or load_settings()

    if cfg.is_production and len(cfg.internal_key) < MIN_INTERNAL_KEY_LENGTH:
        raise RuntimeError(
            f"AI_GATEWAY_INTERNAL_KEY must be configured (>= {MIN_INTERNAL_KEY_LENGTH} characters) in production."
        )

    if cfg.qgen_service_url:
        logger.info("Question generator mode: upstream_http (QGEN_SERVICE_URL)")
    elif cfg.qgen_llm_configured:
        logger.info(
            "Question generator mode: external_llm (source=%s, model=%s)",
            cfg.qgen_llm_config_source,
            cfg.qgen_llm_model,
        )
    else:
        logger.info("Question generator mode: disabled (not configured)")

    if not cfg.internal_key:
        if cfg.allow_insecure_no_auth and not cfg.is_production:
            logger.warning("AI_GATEWAY_INTERNAL_KEY is unset; ALLOW_INSECURE_NO_AUTH=1 active (local dev only).")
        else:
            logger.warning("AI_GATEWAY_INTERNAL_KEY is unset; protected endpoints will fail closed with 401.")

    concurrency_sem = asyncio.Semaphore(cfg.max_concurrent_requests)

    @asynccontextmanager
    async def lifespan(app_instance: FastAPI):
        client = httpx.AsyncClient(transport=transport, follow_redirects=False)
        app_instance.state.http = client
        try:
            yield
        finally:
            await client.aclose()

    docs_url = "/docs" if cfg.enable_docs else None
    redoc_url = "/redoc" if cfg.enable_docs else None
    openapi_url = "/openapi.json" if cfg.enable_docs else None

    app = FastAPI(
        title="CodeBac AI Gateway",
        version="1.0.0",
        docs_url=docs_url,
        redoc_url=redoc_url,
        openapi_url=openapi_url,
        lifespan=lifespan,
    )

    def _is_key_valid(x_internal_key: str | None) -> bool:
        if not cfg.internal_key:
            return bool(cfg.allow_insecure_no_auth and not cfg.is_production)
        if not x_internal_key:
            return False
        try:
            provided = x_internal_key.encode("utf-8")
            expected = cfg.internal_key.encode("utf-8")
        except UnicodeEncodeError:
            return False
        return hmac.compare_digest(provided, expected)

    @app.middleware("http")
    async def security_and_correlation_middleware(request: Request, call_next):
        raw_corr = (request.headers.get("X-Correlation-Id") or "").strip()
        if raw_corr and _CORRELATION_ID_RE.match(raw_corr):
            corr_id = raw_corr
        else:
            corr_id = str(uuid.uuid4())
        request.state.correlation_id = corr_id

        if request.url.path != "/health":
            if not _is_key_valid(request.headers.get("X-Internal-Key")):
                resp = JSONResponse(
                    status_code=401,
                    content={"detail": "invalid or missing X-Internal-Key"},
                )
                resp.headers["X-Correlation-Id"] = corr_id
                return resp

            content_length = request.headers.get("content-length")
            if content_length is not None:
                try:
                    parsed_len = int(content_length)
                except ValueError:
                    resp = JSONResponse(status_code=400, content={"detail": "invalid Content-Length header"})
                    resp.headers["X-Correlation-Id"] = corr_id
                    return resp
                if parsed_len < 0 or parsed_len > cfg.max_request_body_bytes:
                    resp = JSONResponse(status_code=413, content={"detail": "request body exceeds size limit"})
                    resp.headers["X-Correlation-Id"] = corr_id
                    return resp

            if request.method in ("POST", "PUT", "PATCH"):
                chunks = bytearray()
                async for chunk in request.stream():
                    chunks.extend(chunk)
                    if len(chunks) > cfg.max_request_body_bytes:
                        resp = JSONResponse(status_code=413, content={"detail": "request body exceeds size limit"})
                        resp.headers["X-Correlation-Id"] = corr_id
                        return resp
                request._body = bytes(chunks)

            if concurrency_sem.locked():
                resp = JSONResponse(
                    status_code=429,
                    content={"detail": {"code": "rate_limit", "message": "AI gateway at capacity; retry shortly."}},
                )
                resp.headers["X-Correlation-Id"] = corr_id
                return resp

            async with concurrency_sem:
                response = await call_next(request)
                response.headers["X-Correlation-Id"] = corr_id
                return response

        response = await call_next(request)
        response.headers["X-Correlation-Id"] = corr_id
        return response

    def verify_internal_key(x_internal_key: str | None = Header(default=None)) -> None:
        if not _is_key_valid(x_internal_key):
            raise HTTPException(status_code=401, detail="invalid or missing X-Internal-Key")

    async def send_upstream(
        request: Request,
        method: str,
        base_url: str,
        path: str,
        timeout: float,
        json_body: dict[str, Any] | None = None,
    ) -> dict[str, Any]:
        if not base_url:
            raise _service_unavailable("not_configured", "Upstream AI service URL is not configured.")

        corr_id = getattr(request.state, "correlation_id", "")
        headers = {"X-Correlation-Id": corr_id}
        client: httpx.AsyncClient = request.app.state.http
        url = f"{base_url}{path}"
        safe_url = sanitize_url_for_log(url)

        try:
            resp = await client.request(method, url, json=json_body, headers=headers, timeout=max(1.0, timeout))
        except httpx.TimeoutException as exc:
            logger.warning("[%s] Upstream timeout: %s %s (%s)", corr_id, method, safe_url, type(exc).__name__)
            raise _service_unavailable("timeout", "The AI service timed out.") from exc
        except httpx.RequestError as exc:
            logger.warning("[%s] Upstream connection error: %s %s (%s)", corr_id, method, safe_url, type(exc).__name__)
            raise _service_unavailable("connection", "The AI service could not be reached.") from exc

        if resp.status_code >= 400:
            detail = extract_upstream_error_detail(resp)
            if resp.status_code >= 500:
                logger.warning("[%s] Upstream 5xx (%s): %s %s", corr_id, resp.status_code, method, safe_url)
                raise HTTPException(status_code=503, detail=detail)
            raise HTTPException(status_code=resp.status_code, detail=detail)

        try:
            data = resp.json()
        except ValueError as exc:
            raise _service_unavailable("other", "Upstream AI service returned invalid JSON.") from exc

        if not isinstance(data, dict):
            raise _service_unavailable("other", "Upstream AI service returned an unexpected payload.")
        return data

    async def probe_upstream(request: Request, base_url: str, path: str) -> bool | None:
        if not base_url:
            return None
        client: httpx.AsyncClient = request.app.state.http
        try:
            resp = await client.get(
                f"{base_url}{path}",
                headers={"X-Correlation-Id": getattr(request.state, "correlation_id", "")},
                timeout=cfg.health_timeout,
            )
            return resp.status_code == 200
        except httpx.HTTPError:
            return False

    @app.get("/health")
    async def health() -> dict[str, str]:
        return {"status": "healthy", "service": "codebac-ai-gateway"}

    @app.get("/internal/health", dependencies=[Depends(verify_internal_key)])
    async def internal_health(request: Request) -> dict[str, Any]:
        async def probe_qgen() -> bool | None:
            if cfg.qgen_service_url:
                return await probe_upstream(request, cfg.qgen_service_url, "/health")
            if cfg.qgen_llm_configured:
                return True
            return None

        tutor, code_review, summary, qgen = await asyncio.gather(
            probe_upstream(request, cfg.tutor_service_url, "/lessons"),
            probe_upstream(request, cfg.review_service_url, "/openapi.json"),
            probe_upstream(request, cfg.summary_service_url, "/health"),
            probe_qgen(),
        )
        services = {
            "tutor": tutor,
            "codeReview": code_review,
            "summary": summary,
            "questionGenerator": qgen,
        }
        configured = [status for status in services.values() if status is not None]
        ok = bool(configured) and all(configured)
        return {"ok": ok, "services": services}

    @app.post("/tutor/ask", dependencies=[Depends(verify_internal_key)])
    async def tutor_ask(body: TutorAskRequest, request: Request) -> dict[str, Any]:
        payload = build_tutor_upstream_payload(
            message=body.message,
            history=[m.model_dump() for m in body.history],
            lesson_name=body.lesson_name,
            selected_text=body.selected_text,
            language=body.language,
            mode=body.mode,
            allow_full_solution=body.allow_full_solution,
        )
        raw = await send_upstream(
            request, "POST", cfg.tutor_service_url, "/tutor/ask", cfg.tutor_timeout, payload
        )
        return translate_tutor_response(raw)

    @app.get("/lessons", dependencies=[Depends(verify_internal_key)])
    async def lessons(request: Request) -> dict[str, Any]:
        raw = await send_upstream(
            request, "GET", cfg.tutor_service_url, "/lessons", cfg.tutor_timeout
        )
        return translate_lessons_response(raw)

    @app.post("/internal/code-review", dependencies=[Depends(verify_internal_key)])
    async def code_review(body: CodeReviewRequest, request: Request) -> dict[str, Any]:
        payload = build_review_upstream_payload(
            source_code=body.source_code,
            exercise_statement=body.exercise_statement,
            language=body.language,
            reply_language=body.reply_language,
        )
        raw = await send_upstream(
            request, "POST", cfg.review_service_url, "/review", cfg.review_timeout, payload
        )
        return translate_review_response(raw)

    @app.post("/internal/hint", dependencies=[Depends(verify_internal_key)])
    async def hint(body: HintRequest, request: Request) -> dict[str, Any]:
        if not (body.source_code or "").strip():
            return {"hint": "", "isFallback": True}

        payload = build_hint_upstream_payload(
            exercise_statement=body.exercise_statement,
            source_code=body.source_code or "",
            hint_number=body.hint_number,
            language=body.language,
            reply_language=body.reply_language,
        )
        raw = await send_upstream(
            request, "POST", cfg.review_service_url, "/review", cfg.review_timeout, payload
        )
        return translate_hint_response(raw)

    @app.post("/internal/generate-questions", dependencies=[Depends(verify_internal_key)])
    async def generate_questions(body: GenerateQuestionsRequest, request: Request) -> dict[str, Any]:
        if cfg.qgen_service_url:
            batches = plan_question_batches(body.count, body.mcq_count, body.true_false_count)
            raw_questions: list[dict[str, Any]] = []
            deadline = time.monotonic() + cfg.qgen_timeout
            clipped_context = body.context.strip()[:MAX_CONTEXT_CHARS]

            for mcq_count, tf_count in batches:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise _service_unavailable("timeout", "Question generator request budget timed out.")

                batch_payload = {
                    "lesson_id": body.lesson_id,
                    "context": clipped_context,
                    "mcq_count": mcq_count,
                    "true_false_count": tf_count,
                }
                raw = await send_upstream(
                    request,
                    "POST",
                    cfg.qgen_service_url,
                    "/api/v1/question-generator/generate",
                    remaining,
                    batch_payload,
                )
                batch_items = raw.get("questions")
                if isinstance(batch_items, list):
                    raw_questions.extend(item for item in batch_items if isinstance(item, dict))

            questions = translate_generated_questions(raw_questions, body.difficulty)
            return {"questions": questions}

        if cfg.qgen_llm_configured:
            questions = await generate_questions_via_llm(
                client=request.app.state.http,
                settings=cfg,
                context=body.context,
                count=body.count,
                mcq_count=body.mcq_count,
                true_false_count=body.true_false_count,
                difficulty=body.difficulty,
                correlation_id=getattr(request.state, "correlation_id", ""),
            )
            return {"questions": questions}

        raise _service_unavailable("not_configured", "Question generator service URL or LLM API is not configured.")

    @app.post("/internal/summarize-pdf", dependencies=[Depends(verify_internal_key)])
    async def summarize_pdf(body: SummarizePdfRequest, request: Request) -> dict[str, Any]:
        if body.start_page > body.end_page:
            raise HTTPException(status_code=422, detail="startPage must be less than or equal to endPage.")
        if (body.end_page - body.start_page) > MAX_SUMMARY_PAGE_SPAN:
            raise HTTPException(
                status_code=422,
                detail=f"Page range cannot exceed {MAX_SUMMARY_PAGE_SPAN} pages per summary request.",
            )

        pdf_file = body.pdf_file or DEFAULT_PDF_FILE
        if pdf_file not in ALLOWED_PDFS:
            raise HTTPException(
                status_code=400,
                detail=(
                    "pdfFile must be one of the allowed textbook PDFs: "
                    + ", ".join(sorted(ALLOWED_PDFS))
                ),
            )

        payload = build_summary_upstream_payload(
            subject=body.subject,
            unit=body.unit,
            lesson_title=body.lesson_title,
            start_page=body.start_page,
            end_page=body.end_page,
            pdf_file=pdf_file,
        )
        raw = await send_upstream(
            request, "POST", cfg.summary_service_url, "/api/ai/summarize-pdf", cfg.summary_timeout, payload
        )
        return translate_summary_response(raw)

    return app


app = create_app()
