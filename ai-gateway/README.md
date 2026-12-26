# CodeBac AI Gateway (`ai-gateway/`)

Unified FastAPI adapter between `CodeBac.Backend` and the AI team's standalone microservices without modifying their repositories.

## Endpoints

| Gateway Endpoint | Upstream Target | Notes |
|---|---|---|
| `GET /health` | Local liveness | No auth required |
| `GET /internal/health` | Probes configured upstreams | Returns `{ ok, services }` |
| `POST /tutor/ask` | `TUTOR_SERVICE_URL/tutor/ask` | Maps `in_scope` -> `outOfScope`, formats textbook sources, caps history to last 6 messages |
| `GET /lessons` | `TUTOR_SERVICE_URL/lessons` | Flattens `{ unit: [lessons] }` to `{ lessons: [...] }` |
| `POST /internal/code-review` | `REVIEW_SERVICE_URL/review` | Maps rich JSON (`looksCorrect`, `suggestions`, `syntaxError`) |
| `POST /internal/hint` | `REVIEW_SERVICE_URL/review` | Returns `{ isFallback: true }` when student has no code or reply contains code fences |
| `POST /internal/generate-questions` | `QGEN_SERVICE_URL` (override) or External LLM API (`QGEN_LLM_*`) | Uses OpenAI-compatible `/chat/completions` (`response_format: json_object` with automatic 400 fallback, sequential batches `<= 5/req`, prior-question dedupe, Arabic matching normalization) |
| `POST /internal/summarize-pdf` | `SUMMARY_SERVICE_URL/api/ai/summarize-pdf` | Translates `camelCase` <-> `snake_case`; enforces the strict 3-file textbook PDF allowlist (`400` for other plain names, `422` for traversal/path characters) |

## Question Generator Configuration Precedence

1. Explicit process env (`QGEN_LLM_BASE_URL`, `QGEN_LLM_API_KEY`, `QGEN_LLM_MODEL`)
2. Local `ai-gateway/.env` (gitignored)
3. Optional local-dev fallback file referenced by `QGEN_LLM_ENV_FILE` (reads `LLM_*` in memory only, never logs secrets)

At startup, the gateway logs which config source is active without printing any API key values. If `QGEN_SERVICE_URL` is set, it takes precedence over `QGEN_LLM_*`.

## Run Locally

```powershell
cd ai-gateway
python -m uvicorn main:app --host 127.0.0.1 --port 8200 --reload
```

## Run Tests

```powershell
python -m pytest ai-gateway/tests/ -q
```

## Configuration

Copy `.env.example` to your local environment variables (never commit real secrets). Always set `AI_GATEWAY_INTERNAL_KEY` in production to match `AiService:InternalKey` on `CodeBac.Backend`.

| Variable | Default | Purpose |
|---|---|---|
| `AI_GATEWAY_INTERNAL_KEY` | empty (dev only) | Shared secret validated via `X-Internal-Key` against backend `AiService:InternalKey` |
| `TUTOR_SERVICE_URL` / `REVIEW_SERVICE_URL` / `SUMMARY_SERVICE_URL` | `http://127.0.0.1:8000` / `:8001` / `:8002` | Private upstream AI service URLs |
| `QGEN_SERVICE_URL` | empty | Optional dedicated question-generator service (takes precedence over `QGEN_LLM_*`) |
| `QGEN_LLM_BASE_URL`, `QGEN_LLM_API_KEY`, `QGEN_LLM_MODEL`, `QGEN_LLM_TEMPERATURE` | empty / `0.3` | OpenAI-compatible LLM configuration for question generation |
| `QGEN_LLM_ENV_FILE` | empty | Optional local-dev fallback file path (read in memory only) |
| `TUTOR_TIMEOUT` / `REVIEW_TIMEOUT` / `SUMMARY_TIMEOUT` | `60` seconds | Upstream deadlines for tutor/review/summary |
| `QGEN_TIMEOUT` | `110` seconds | Upstream deadline for question generation |
| `HEALTH_TIMEOUT` | `3` seconds | Upstream health probe timeout |

Backend deadlines are intentionally longer (`AiService:TimeoutSeconds=80` for tutor/review/summary and `QuestionGenerationTimeoutSeconds=150` for QGEN) so the gateway reports a structured `503` before the API request times out.

### Summary PDF allowlist

`POST /internal/summarize-pdf` accepts only these textbook filenames (mirroring `summary_AI`):

- `ICT_AR__Sec1_Tr1.pdf` (also the default when `pdfFile` is omitted)
- `Programming-ArtificialIntelligence-Ar-EB-part1_compressed.pdf`
- `Programming-ArtificialIntelligence-Ar-EB-part2_compressed.pdf`

Any other plain filename returns `400 Bad Request`; path separators, traversal (`..`), drive letters, or null bytes are rejected with `422`.

### Deployment (Render)

`render.yaml` defines `codebac-ai-gateway` (`dockerfilePath: ./ai-gateway/Dockerfile`, `dockerContext: ./ai-gateway`, port `8200`, health `/health`, region `frankfurt`) as the single integration boundary. Keep upstream AI services private and configure:

- `AI_GATEWAY_INTERNAL_KEY` (same value as backend `AiService__InternalKey`)
- `TUTOR_SERVICE_URL`, `REVIEW_SERVICE_URL`, `SUMMARY_SERVICE_URL`, `QGEN_SERVICE_URL` and/or `QGEN_LLM_*`
- timeout env vars (`TUTOR_TIMEOUT=60`, `REVIEW_TIMEOUT=60`, `SUMMARY_TIMEOUT=60`, `QGEN_TIMEOUT=110`)

Then point backend `AiService__BaseUrl` at the gateway URL (e.g. `https://<codebac-ai-gateway>.onrender.com`).

