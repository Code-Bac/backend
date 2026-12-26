# CodeBac AI Gateway Contract (`ai-gateway/`)

This document defines the unified HTTP/JSON contract between `CodeBac.Backend` (`AiServiceClient`) and the Python FastAPI **AI Gateway adapter** (`ai-gateway/`), which bridges all upstream AI team microservices without modifying their original repositories.

> **Scope note:** Personalization, weak-topic analytics, and learning recommendations remain **100% backend-owned** (`WeakTopicService` / `RecommendationService`). There is no external AI recommendations endpoint or dependency.

---

## Architecture & Upstream Routing

| Gateway Endpoint | Auth | Upstream Target | Notes |
|---|---|---|---|
| `GET /health` | None | Local liveness | Returns `{ status, service }` |
| `GET /internal/health` | `X-Internal-Key` | Concurrent probes to configured upstreams | Returns `{ ok, services: { tutor, codeReview, summary, questionGenerator } }` |
| `POST /tutor/ask` | `X-Internal-Key` | `TUTOR_SERVICE_URL/tutor/ask` (`codebac-ai-newwww :8000`) | Maps `in_scope` -> `outOfScope`, formats textbook citations, caps history to last 6 messages |
| `GET /lessons` | `X-Internal-Key` | `TUTOR_SERVICE_URL/lessons` (`codebac-ai-newwww :8000`) | Flattens `{ unit: [lessons] }` to `{ lessons: [...] }` with deterministic ASCII IDs |
| `POST /internal/code-review` | `X-Internal-Key` | `REVIEW_SERVICE_URL/review` (`codebac-ai-newwww :8001`) | Returns structured `{ feedback, looksCorrect, suggestions, syntaxError }` |
| `POST /internal/hint` | `X-Internal-Key` | `REVIEW_SERVICE_URL/review` (`codebac-ai-newwww :8001`) | Socratic hint; returns `{ hint: "", isFallback: true }` when student has no code or output leaks a code fence |
| `POST /internal/generate-questions` | `X-Internal-Key` | `QGEN_SERVICE_URL` (override) or External LLM API (`QGEN_LLM_*` / `QGEN_LLM_ENV_FILE`) | Sequential batches (`<= 5/req` for LLM, `<= 3/req` for HTTP), `response_format: json_object` with 400 fallback, cross-batch dedupe, Arabic answer normalization |
| `POST /internal/summarize-pdf` | `X-Internal-Key` | `SUMMARY_SERVICE_URL/api/ai/summarize-pdf` (`summary_AI :8002`) | Summarizes textbook PDF page range and returns `mainPoints` + `keyConcepts` |
| `POST /internal/index` | `X-Internal-Key` | Optional indexing hook | Retained in `IAiService` contract; not currently served by upstream `ai-gateway` |

---

## Protocol Rules

- **Authentication header:** `X-Internal-Key: <AiService:InternalKey>` sent on outbound calls when configured and validated in `ai-gateway` using UTF-8 constant-time `hmac.compare_digest` (never logged).
- **Correlation header:** `X-Correlation-Id: <correlation-id>` forwarded on every request (printable ASCII only).
- **Timeouts & retries:**
  - `AiService:TimeoutSeconds` defaults to `80` seconds (backend); gateway upstream deadlines default to `60s` for tutor/code-review/summary so the gateway times out first with a structured `503`.
  - `AiService:QuestionGenerationTimeoutSeconds` is set to `150` seconds in `appsettings.json` (nullable in `AiServiceOptions`; falls back to `max(150, TimeoutSeconds)` if unset); gateway `QGEN_TIMEOUT` defaults to `110s`.
  - `AiService:MaxRetryAttempts` defaults to `0` for slow LLM calls.
  - Per-operation timeouts execute inside Polly's `TimeoutGenerator` via `AiErrorParser.RequestTimeoutKey`.
  - `503` responses whose `detail.code` is `rate_limit`, `auth`, or `not_configured` are never retried.
- **Structured error propagation:** `AiErrorParser` reads up to 8 KB of upstream error JSON and surfaces `detail.code` via `ProblemDetails.Extensions["aiReason"]` without exposing internal stack traces or secrets.
- **No PII:** Never send user emails, full names, phone numbers, or account identifiers to AI services.
- **Output validation & guards:**
  - Backend caps lengths/counts across tutor answers, sources, code-review suggestions (max 3), hints, generated questions, summaries (max 16,000 chars), main points (max 20), and glossary concepts (max 30, deduplicated).
  - `SolutionLeakGuard` blocks triple-backtick fences and whitespace-normalized exact matches (`>= 8` chars) of `exercise.SolutionCode` in both `solver` tutor replies and Socratic hints.
  - `QuestionTypes.Normalize` maps `"true_false"` / `"TrueFalse"` -> `"TrueFalse"`, otherwise `"MultipleChoice"`.
- **Optional First-Secondary question bank import:**
  - `Seed:ImportQuestionBank` defaults to `false` (opt-in via `Seed:QuestionBankPath` pointing to `questions_all.json`).
  - Imports validated `grade == "first"` rows only (Secondary 2 remains deferred per `DEF-2`), idempotently deduplicated by `(LessonId, NormalizedQuestionText)`.

---

## Endpoints & JSON Examples

### 1. `POST /tutor/ask` (RAG Tutor)

**Request**
```json
{
  "message": "How does a while loop stop in Python?",
  "history": [
    { "role": "user", "content": "What is a loop?" },
    { "role": "assistant", "content": "A loop repeats a block of code while a condition holds." }
  ],
  "weakTopics": ["Loops & Iteration"],
  "lessonId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "lessonName": "الحلقات التكرارية",
  "selectedText": "while condition:",
  "language": "ar",
  "mode": "tutor",
  "allowFullSolution": false
}
```

**Response (`200 OK`)**
```json
{
  "answer": "حلقة while تتحقق من الشرط قبل كل تكرار وتتوقف عندما يصبح الشرط False.",
  "sources": [
    {
      "sourceType": "textbook",
      "sourceId": "tb_a1b2c3d4e5f60718_p42",
      "title": "الحلقات التكرارية (صفحة 42)"
    }
  ],
  "citations": ["الحلقات التكرارية (صفحة 42)"],
  "outOfScope": false
}
```

---

### 2. `GET /lessons` (Indexed RAG Lessons)

**Response (`200 OK`)**
```json
{
  "lessons": [
    {
      "lessonId": "ls_0123456789abcdef",
      "title": "تقنيات المعلومات للسلامة [1]: التشفير",
      "unitTitle": "الوحدة الثانية: الأمن السيبراني"
    }
  ]
}
```

---

### 3. `POST /internal/code-review`

**Request**
```json
{
  "exerciseStatement": "Read two integers and print their sum.",
  "language": "python",
  "sourceCode": "a = int(input())\nb = int(input())\nprint(a + b)",
  "replyLanguage": "ar",
  "testResults": [
    {
      "input": "3\n5\n",
      "executionStatus": "Success",
      "passed": true,
      "isHidden": false
    }
  ]
}
```

**Response (`200 OK`)**
```json
{
  "feedback": "حل واضح ومختصر ويؤدي المطلوب بدقة.",
  "looksCorrect": true,
  "suggestions": [
    {
      "title": "إضافة تعليقات توضيحية",
      "why": "يساعد على قراءة الكود بسهولة عند التوسع.",
      "example": "    total = a + b"
    }
  ],
  "syntaxError": null
}
```

*(Backend stores structured reviews as compact JSON in `EXERCISE_SUBMISSIONS.ai_feedback` via `CodeReviewFeedbackCodec`, keeping legacy plain-text rows readable with zero DB migration. Correct submissions auto-trigger review on submit; incorrect submissions are reviewed on demand only via `POST /api/v1/exercises/{id}/submissions/{submissionId}/review`, which is rate-limited and single-flight with a max of 3 worker retries.)*

---

### 4. `POST /internal/hint`

**Request**
```json
{
  "exerciseStatement": "Read two integers and print their sum.",
  "sourceCode": "a = input()",
  "hintNumber": 1,
  "language": "python",
  "replyLanguage": "ar"
}
```

**Response (`200 OK` — Socratic hint)**
```json
{
  "hint": "تذكّر أن دالة input() تعيد نصًا — ما الدالة التي تحوّل النص إلى عدد صحيح قبل الجمع؟",
  "isFallback": false
}
```

**Response (`200 OK` — explicit fallback)**
```json
{
  "hint": "",
  "isFallback": true
}
```

---

### 5. `POST /internal/generate-questions`

**Request**
```json
{
  "lessonId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "count": 4,
  "difficulty": "Medium",
  "context": "Python operators include addition, subtraction, multiplication, division, and exponentiation using **.",
  "mcqCount": 2,
  "trueFalseCount": 2
}
```

**Response (`200 OK`)**
```json
{
  "questions": [
    {
      "questionText": "ما ناتج print(2 ** 3)؟",
      "questionType": "MultipleChoice",
      "difficulty": "Medium",
      "options": ["6", "8", "9", "4"],
      "correctIndex": 1,
      "explanation": "المعامل ** يرفع للأس في بايثون."
    },
    {
      "questionText": "المعامل ** يستخدم لحساب الأس في بايثون.",
      "questionType": "TrueFalse",
      "difficulty": "Medium",
      "options": ["صح", "خطأ"],
      "correctIndex": 0,
      "explanation": "نعم، ** هو معامل الأس."
    }
  ]
}
```

*(Backend requires `lesson.Content.Trim().Length >= 50` and saves all generated questions as `PendingReview` `ContentRevision` rows awaiting reviewer approval.)*

---

### 6. `POST /internal/summarize-pdf`

**Request**
```json
{
  "subject": "البرمجة والذكاء الاصطناعي",
  "unit": "وحدة الأمن السيبراني",
  "lessonTitle": "درس التشفير",
  "startPage": 10,
  "endPage": 14,
  "pdfFile": "ICT_AR__Sec1_Tr1.pdf"
}
```

> PDF allowlist (mirrored in `summary_AI`, `ai-gateway`, and the backend admin endpoint): only
> `ICT_AR__Sec1_Tr1.pdf`, `Programming-ArtificialIntelligence-Ar-EB-part1_compressed.pdf`, and
> `Programming-ArtificialIntelligence-Ar-EB-part2_compressed.pdf` are accepted; omitting
> `pdfFile` defaults to `ICT_AR__Sec1_Tr1.pdf`. Other plain filenames return `400`;
> traversal/path-separator/drive-letter/null-byte values return `422`.

**Response (`200 OK`)**
```json
{
  "lessonTitle": "درس التشفير",
  "summary": "يتناول هذا الدرس أساسيات التشفير لحماية البيانات أثناء النقل والتخزين.",
  "mainPoints": [
    "التشفير المتماثل يستخدم مفتاحًا واحدًا",
    "التشفير غير المتماثل يستخدم مفتاحين"
  ],
  "keyConcepts": [
    {
      "term": "التشفير المتماثل",
      "definition": "طريقة تشفير تستخدم نفس المفتاح للتشفير وفك التشفير."
    }
  ]
}
```

*(Backend endpoint `POST /api/v1/admin/ai/generate-summary` creates `PendingReview` `ContentRevision` rows for `summary` and optional `glossary` terms; nothing is published until approved.)*

---

### 7. `GET /health` & `GET /internal/health`

**`GET /health` (`200 OK`, unauthenticated)**
```json
{
  "status": "healthy",
  "service": "codebac-ai-gateway"
}
```

**`GET /internal/health` (`200 OK`, `X-Internal-Key`)**
```json
{
  "ok": true,
  "services": {
    "tutor": true,
    "codeReview": true,
    "summary": true,
    "questionGenerator": null
  }
}
```
*(Unconfigured upstreams report `null` and do not fail readiness; if zero upstreams are configured, `ok` is `false`.)*
