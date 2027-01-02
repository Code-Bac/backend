"""Pure contract translation helpers between CodeBac.Backend and upstream AI services."""

from __future__ import annotations

import hashlib
import re
from typing import Any

import httpx

MAX_TUTOR_QUESTION_LEN = 1000
MAX_TUTOR_SELECTED_TEXT_LEN = 1000
MAX_TUTOR_HISTORY_MESSAGES = 6
MAX_TUTOR_HISTORY_CONTENT_LEN = 2000
MAX_REVIEW_CODE_LEN = 5000
MAX_REVIEW_TASK_LEN = 1000
MAX_QGEN_TOTAL = 20
MAX_QGEN_BATCH = 3
MAX_SUGGESTIONS = 3

SOLVER_PREFIX_AR = "أرشدني خطوة بخطوة بتلميح فقط ولا تعطِ الحل الكامل: "
SOLVER_PREFIX_EN = "Guide me step by step with a hint only; do not give the full solution: "


def _truncate(text: str | None, max_len: int) -> str:
    cleaned = (text or "").strip()
    return cleaned if len(cleaned) <= max_len else cleaned[:max_len]


def _truncate_code(text: str | None, max_len: int) -> str:
    cleaned = (text or "").strip("\r\n")
    return cleaned if len(cleaned) <= max_len else cleaned[:max_len]


def _normalize_whitespace(text: str) -> str:
    return re.sub(r"\s+", " ", text).strip()


def _normalize_arabic_match(text: str) -> str:
    """Light Arabic normalization for answer matching (whitespace, alef forms, taa marbuta)."""
    cleaned = _normalize_whitespace(text).lower()
    cleaned = cleaned.replace("أ", "ا").replace("إ", "ا").replace("آ", "ا")
    cleaned = cleaned.replace("ة", "ه")
    return cleaned


def _stable_id(prefix: str, *parts: str, suffix: str = "") -> str:
    """Build a deterministic, ASCII, whitespace-free identifier (<= 128 chars) for Backend contract compliance."""
    raw = "|".join(p.strip() for p in parts if p is not None)
    digest = hashlib.sha256(raw.encode("utf-8")).hexdigest()[:16]
    return f"{prefix}_{digest}{suffix}"[:128]


# ── Tutor (codebac-ai-newwww :8000) ─────────────────────────────────────────


def build_tutor_upstream_payload(
    *,
    message: str,
    history: list[dict[str, str]] | None = None,
    lesson_name: str | None = None,
    selected_text: str | None = None,
    language: str = "ar",
    mode: str = "tutor",
    allow_full_solution: bool = False,
) -> dict[str, Any]:
    raw_message = (message or "").strip()
    if mode.strip().lower() == "solver" and not allow_full_solution:
        prefix = SOLVER_PREFIX_EN if language.strip().lower() == "en" else SOLVER_PREFIX_AR
        question = _truncate(f"{prefix}{raw_message}", MAX_TUTOR_QUESTION_LEN)
    else:
        question = _truncate(raw_message, MAX_TUTOR_QUESTION_LEN)

    safe_history: list[dict[str, str]] = []
    for item in (history or [])[-MAX_TUTOR_HISTORY_MESSAGES:]:
        role = (item.get("role") or "").strip().lower()
        content = _truncate(item.get("content"), MAX_TUTOR_HISTORY_CONTENT_LEN)
        if role in ("user", "assistant") and content:
            safe_history.append({"role": role, "content": content})

    payload: dict[str, Any] = {
        "question": question,
        "history": safe_history,
    }
    if lesson_name and lesson_name.strip():
        payload["lesson"] = lesson_name.strip()
    if selected_text and selected_text.strip():
        payload["selected_text"] = _truncate(selected_text, MAX_TUTOR_SELECTED_TEXT_LEN)
    return payload


def translate_tutor_response(raw: dict[str, Any]) -> dict[str, Any]:
    answer = str(raw.get("answer") or "").strip()
    in_scope = bool(raw.get("in_scope", True))

    sources: list[dict[str, str]] = []
    citations: list[str] = []
    raw_sources = raw.get("sources")
    for entry in raw_sources if isinstance(raw_sources, list) else []:
        if not isinstance(entry, dict):
            continue
        unit = str(entry.get("unit") or "").strip()
        lesson = str(entry.get("lesson") or "").strip()
        page = entry.get("page")
        page_str = str(page).strip() if page is not None else ""
        label = lesson or unit or "Textbook"
        title = f"{label} (صفحة {page_str})" if page_str else label
        page_suffix = f"_p{re.sub(r'[^0-9A-Za-z]', '', page_str)}" if page_str else ""
        source_id = _stable_id("tb", unit, lesson, page_str, suffix=page_suffix) if (unit or lesson or page_str) else "textbook"
        sources.append(
            {
                "sourceType": "textbook",
                "sourceId": source_id,
                "title": title[:256],
            }
        )
        citations.append(title[:256])

    return {
        "answer": answer,
        "sources": sources,
        "citations": citations,
        "outOfScope": not in_scope,
    }


def translate_lessons_response(raw: dict[str, Any]) -> dict[str, list[dict[str, str]]]:
    lessons: list[dict[str, str]] = []
    for unit_title, lesson_names in (raw or {}).items():
        if not isinstance(lesson_names, list):
            continue
        clean_unit = str(unit_title).strip()
        for name in lesson_names:
            clean_name = str(name or "").strip()
            if clean_name:
                lessons.append(
                    {
                        "lessonId": _stable_id("ls", clean_unit, clean_name),
                        "title": clean_name,
                        "unitTitle": clean_unit,
                    }
                )
    return {"lessons": lessons}


# ── Code Review & Socratic Hints (codebac-ai-newwww :8001) ──────────────────


def build_review_upstream_payload(
    *,
    source_code: str,
    exercise_statement: str | None = None,
    language: str = "python",
    reply_language: str = "ar",
) -> dict[str, Any]:
    clean_lang = re.sub(r"[^A-Za-z+#]", "", (language or "python"))[:20] or "python"
    clean_reply_lang = "en" if (reply_language or "ar").strip().lower() == "en" else "ar"

    payload: dict[str, Any] = {
        "code": _truncate_code(source_code, MAX_REVIEW_CODE_LEN),
        "language": clean_lang,
        "reply_language": clean_reply_lang,
    }
    if exercise_statement and exercise_statement.strip():
        payload["task"] = _truncate(exercise_statement, MAX_REVIEW_TASK_LEN)
    return payload


def translate_review_response(raw: dict[str, Any]) -> dict[str, Any]:
    feedback = str(raw.get("feedback") or "").strip()
    looks_correct = raw.get("looks_correct")
    if not isinstance(looks_correct, bool):
        looks_correct = None

    suggestions: list[dict[str, Any]] = []
    raw_suggestions = raw.get("suggestions")
    for item in (raw_suggestions if isinstance(raw_suggestions, list) else [])[:MAX_SUGGESTIONS]:
        if not isinstance(item, dict):
            continue
        title = str(item.get("title") or "").strip()
        why = str(item.get("why") or "").strip()
        if not title or not why:
            continue
        example_raw = item.get("example")
        example = str(example_raw).strip("\n") if example_raw else None
        if example and example.lower() in ("null", "none"):
            example = None
        suggestions.append({"title": title, "why": why, "example": example})

    syntax_error_raw = raw.get("syntax_error")
    syntax_error = str(syntax_error_raw).strip() if syntax_error_raw else None

    return {
        "feedback": feedback,
        "looksCorrect": looks_correct,
        "suggestions": suggestions,
        "syntaxError": syntax_error,
    }


def build_hint_upstream_payload(
    *,
    exercise_statement: str,
    source_code: str,
    hint_number: int,
    language: str = "python",
    reply_language: str = "ar",
) -> dict[str, Any]:
    is_en = (reply_language or "ar").strip().lower() == "en"
    if is_en:
        hint_guidance = (
            "Hint #1 (general conceptual hint, no solution code): "
            if hint_number <= 1
            else f"Hint #{hint_number} (more specific to the current mistake, without revealing the full solution or fixed code): "
        )
    else:
        hint_guidance = (
            "تلميح #1 (مفاهيمي عام، بدون أي كود حل): "
            if hint_number <= 1
            else f"تلميح #{hint_number} (محدد أكثر للخطأ الحالي، بدون كشف الحل الكامل أو كتابة الكود المصحح): "
        )
    task = _truncate(f"{hint_guidance}{exercise_statement.strip()}", MAX_REVIEW_TASK_LEN)
    return build_review_upstream_payload(
        source_code=source_code,
        exercise_statement=task,
        language=language,
        reply_language=reply_language,
    )


def translate_hint_response(raw: dict[str, Any]) -> dict[str, Any]:
    looks_correct = raw.get("looks_correct")
    feedback = str(raw.get("feedback") or "").strip()

    # Fallback safely to DB-authored hints if input wasn't code, feedback is empty,
    # or the model accidentally included a markdown code fence.
    if looks_correct is None or not feedback or "```" in feedback:
        return {"hint": "", "isFallback": True}

    return {"hint": feedback, "isFallback": False}


# ── Question Generator (question-generation Colab/FastAPI) ──────────────────


def plan_question_batches(
    count: int,
    mcq_count: int | None = None,
    true_false_count: int | None = None,
    max_batch: int = MAX_QGEN_BATCH,
) -> list[tuple[int, int]]:
    """Split requested MCQ + True/False totals into upstream-safe batches of 1..max_batch items."""
    batch_limit = max(1, max_batch)
    if mcq_count is not None or true_false_count is not None:
        rem_mcq = max(0, mcq_count or 0)
        rem_tf = max(0, true_false_count or 0)
        total = rem_mcq + rem_tf
        if total == 0:
            total = max(1, min(count, MAX_QGEN_TOTAL))
            rem_mcq = (total * 2 + 2) // 3  # default ~2/3 MCQ, ~1/3 True/False
            rem_tf = total - rem_mcq
        elif total > MAX_QGEN_TOTAL:
            # Cap total to MAX_QGEN_TOTAL while keeping MCQ slots first.
            rem_mcq = min(rem_mcq, MAX_QGEN_TOTAL)
            rem_tf = min(rem_tf, MAX_QGEN_TOTAL - rem_mcq)
    else:
        total = max(1, min(count, MAX_QGEN_TOTAL))
        rem_mcq = (total * 2 + 2) // 3  # ~2/3 MCQ, ~1/3 True/False
        rem_tf = total - rem_mcq

    batches: list[tuple[int, int]] = []
    while rem_mcq > 0 or rem_tf > 0:
        b_mcq = min(rem_mcq, batch_limit)
        space = batch_limit - b_mcq
        b_tf = min(rem_tf, space)
        if b_mcq + b_tf == 0:
            break
        batches.append((b_mcq, b_tf))
        rem_mcq -= b_mcq
        rem_tf -= b_tf
    return batches


def translate_generated_questions(
    raw_questions: list[dict[str, Any]],
    default_difficulty: str | None = None,
) -> list[dict[str, Any]]:
    difficulty = (default_difficulty or "").strip() or "Medium"
    seen: set[str] = set()
    results: list[dict[str, Any]] = []

    for item in raw_questions:
        if not isinstance(item, dict):
            continue
        question_text = str(item.get("question") or "").strip()
        if not question_text:
            continue
        dedupe_key = _normalize_whitespace(question_text).lower()
        if dedupe_key in seen:
            continue

        raw_options = item.get("options")
        if not isinstance(raw_options, list):
            continue
        options = [str(o).strip() for o in raw_options if o is not None and str(o).strip()]
        if len(options) < 2 or len(options) > 6:
            continue

        raw_correct = item.get("correct_answer")
        correct_answer = str(raw_correct).strip() if raw_correct is not None else ""
        if not correct_answer:
            continue
        try:
            correct_index = options.index(correct_answer)
        except ValueError:
            normalized_target = _normalize_arabic_match(correct_answer)
            correct_index = next(
                (idx for idx, opt in enumerate(options) if _normalize_arabic_match(opt) == normalized_target),
                -1,
            )
            if correct_index < 0:
                continue

        qtype_raw = str(item.get("question_type") or "mcq").strip().lower()
        question_type = "TrueFalse" if qtype_raw == "true_false" else "MultipleChoice"

        explanation_raw = str(item.get("explanation") or "").strip()
        explanation = explanation_raw if explanation_raw else None

        seen.add(dedupe_key)
        results.append(
            {
                "questionText": question_text,
                "questionType": question_type,
                "difficulty": difficulty,
                "options": options,
                "correctIndex": correct_index,
                "explanation": explanation,
            }
        )

    return results


# ── Lesson Summary AI (summary_AI :8002) ────────────────────────────────────


def build_summary_upstream_payload(
    *,
    subject: str | None,
    unit: str,
    lesson_title: str,
    start_page: int,
    end_page: int,
    pdf_file: str | None = None,
) -> dict[str, Any]:
    payload: dict[str, Any] = {
        "subject": (subject or "").strip() or "البرمجة والذكاء الاصطناعي",
        "unit": unit.strip(),
        "lesson_title": lesson_title.strip(),
        "start_page": start_page,
        "end_page": end_page,
    }
    if pdf_file and pdf_file.strip():
        payload["pdf_file"] = pdf_file.strip()
    return payload


def translate_summary_response(raw: dict[str, Any]) -> dict[str, Any]:
    raw_points = raw.get("main_points")
    main_points = [str(p).strip() for p in (raw_points if isinstance(raw_points, list) else []) if p is not None and str(p).strip()]
    key_concepts: list[dict[str, str]] = []
    raw_concepts = raw.get("key_concepts")
    for item in raw_concepts if isinstance(raw_concepts, list) else []:
        if not isinstance(item, dict):
            continue
        term = str(item.get("term") or "").strip()
        definition = str(item.get("definition") or "").strip()
        if term and definition:
            key_concepts.append({"term": term, "definition": definition})

    return {
        "lessonTitle": str(raw.get("lesson_title") or "").strip(),
        "summary": str(raw.get("summary") or "").strip(),
        "mainPoints": main_points,
        "keyConcepts": key_concepts,
    }


# ── Shared Error Mapping ────────────────────────────────────────────────────

SAFE_ERROR_CODES = frozenset({"rate_limit", "timeout", "auth", "connection", "not_configured", "other"})
SAFE_ERROR_MESSAGES = {
    "rate_limit": "Upstream AI service rate limit exceeded.",
    "timeout": "Upstream AI service timed out.",
    "auth": "Upstream AI service authentication failed.",
    "connection": "Upstream AI service could not be reached.",
    "not_configured": "Upstream AI service is not configured.",
}


def extract_upstream_error_detail(response: httpx.Response) -> dict[str, str]:
    """Map upstream errors to allowlisted codes and sanitized messages (never echo raw 5xx internals)."""
    try:
        body = response.json()
    except ValueError:
        body = None

    code = "other"
    if isinstance(body, dict):
        detail = body.get("detail")
        if isinstance(detail, dict):
            raw_code = str(detail.get("code") or "other").strip().lower()
            if raw_code in SAFE_ERROR_CODES:
                code = raw_code
            if response.status_code < 500:
                raw_msg = str(detail.get("message") or "").strip()
                if raw_msg:
                    return {"code": code, "message": raw_msg[:200]}
        elif isinstance(detail, str) and detail.strip() and response.status_code < 500:
            return {"code": "other", "message": detail.strip()[:200]}

    if response.status_code == 429:
        code = "rate_limit"
    elif response.status_code in (401, 403):
        code = "auth"

    message = SAFE_ERROR_MESSAGES.get(
        code,
        f"Upstream AI service returned HTTP {response.status_code}.",
    )
    return {"code": code, "message": message}

