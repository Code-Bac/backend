"""CodeBac AI Gateway Adapter (FastAPI).

Unifies the AI team's standalone FastAPI microservices behind one internal contract
and shared-secret boundary consumed by CodeBac.Backend's AiServiceClient:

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
import uuid
from contextlib import asynccontextmanager
from typing import Any

import httpx
from fastapi import Depends, FastAPI, Header, HTTPException, Request
from pydantic import BaseModel, ConfigDict, Field, field_validator

from config import GatewaySettings, load_settings
from qgen_llm import generate_questions_via_llm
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


class CamelModel(BaseModel):
    model_config = ConfigDict(populate_by_name=True)


class HistoryMessage(CamelModel):
    role: str
    content: str


class TutorAskRequest(CamelModel):
    message: str = Field(min_length=1)
    history: list[HistoryMessage] = Field(default_factory=list)
    weak_topics: list[str] = Field(default_factory=list, alias="weakTopics")
    lesson_id: str | None = Field(default=None, alias="lessonId")
    lesson_name: str | None = Field(default=None, alias="lessonName")
    selected_text: str | None = Field(default=None, alias="selectedText")
    language: str = "ar"
    mode: str = "tutor"
    allow_full_solution: bool = Field(default=False, alias="allowFullSolution")

    @field_validator("message")
    @classmethod
    def _non_blank_message(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("message must not be blank")
        return value


class CodeReviewRequest(CamelModel):
    exercise_statement: str | None = Field(default=None, alias="exerciseStatement")
    language: str = "python"
    source_code: str = Field(alias="sourceCode")
    reply_language: str = Field(default="ar", alias="replyLanguage")
    test_results: list[dict[str, Any]] = Field(default_factory=list, alias="testResults")

    @field_validator("source_code")
    @classmethod
    def _non_blank_source_code(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("sourceCode must not be blank")
        return value


class HintRequest(CamelModel):
    exercise_statement: str = Field(alias="exerciseStatement")
    source_code: str | None = Field(default=None, alias="sourceCode")
    hint_number: int = Field(default=1, ge=1, alias="hintNumber")
    language: str = "python"
    reply_language: str = Field(default="ar", alias="replyLanguage")


    @field_validator("exercise_statement")
    @classmethod
    def _non_blank_statement(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("exerciseStatement must not be blank")
        return value


class GenerateQuestionsRequest(CamelModel):
    lesson_id: str | None = Field(default=None, alias="lessonId")
    context: str = Field(min_length=50)
    count: int = Field(default=3, ge=1, le=20)
    mcq_count: int | None = Field(default=None, ge=0, le=20, alias="mcqCount")
    true_false_count: int | None = Field(default=None, ge=0, le=20, alias="trueFalseCount")
    difficulty: str | None = None

    @field_validator("context")
    @classmethod
    def _non_blank_context(cls, value: str) -> str:
        if len(value.strip()) < 50:
            raise ValueError("context must contain at least 50 non-whitespace characters")
        return value


class SummarizePdfRequest(CamelModel):
    subject: str | None = None
    unit: str = Field(min_length=1)
    lesson_title: str = Field(min_length=1, alias="lessonTitle")
    start_page: int = Field(ge=1, alias="startPage")
    end_page: int = Field(ge=1, alias="endPage")
    pdf_file: str | None = Field(default=None, alias="pdfFile")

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
        logger.warning("AI_GATEWAY_INTERNAL_KEY is unset; internal authentication is disabled (dev mode only).")

    @asynccontextmanager
    async def lifespan(app_instance: FastAPI):
        client = httpx.AsyncClient(transport=transport)
        app_instance.state.http = client
        try:
            yield
        finally:
            await client.aclose()

    app = FastAPI(title="CodeBac AI Gateway", version="1.0.0", lifespan=lifespan)

    @app.middleware("http")
    async def correlation_middleware(request: Request, call_next):
        raw_corr = (request.headers.get("X-Correlation-Id") or "").strip()
        if raw_corr and len(raw_corr) <= 128 and all(32 <= ord(ch) <= 126 for ch in raw_corr):
            corr_id = raw_corr
        else:
            corr_id = str(uuid.uuid4())
        request.state.correlation_id = corr_id
        response = await call_next(request)
        response.headers["X-Correlation-Id"] = corr_id
        return response

    def verify_internal_key(x_internal_key: str | None = Header(default=None)) -> None:
        if not cfg.internal_key:
            return
        if not x_internal_key or not hmac.compare_digest(
            x_internal_key.encode("utf-8"),
            cfg.internal_key.encode("utf-8"),
        ):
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

        try:
            resp = await client.request(method, url, json=json_body, headers=headers, timeout=timeout)
        except httpx.TimeoutException as exc:
            logger.warning("[%s] Upstream timeout: %s %s (%s)", corr_id, method, url, type(exc).__name__)
            raise _service_unavailable("timeout", "The AI service timed out.") from exc
        except httpx.RequestError as exc:
            logger.warning("[%s] Upstream connection error: %s %s (%s)", corr_id, method, url, type(exc).__name__)
            raise _service_unavailable("connection", "The AI service could not be reached.") from exc

        if resp.status_code >= 400:
            detail = extract_upstream_error_detail(resp)
            if resp.status_code >= 500:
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

            for mcq_count, tf_count in batches:
                batch_payload = {
                    "lesson_id": body.lesson_id,
                    "context": body.context,
                    "mcq_count": mcq_count,
                    "true_false_count": tf_count,
                }
                raw = await send_upstream(
                    request,
                    "POST",
                    cfg.qgen_service_url,
                    "/api/v1/question-generator/generate",
                    cfg.qgen_timeout,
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

