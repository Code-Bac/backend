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
| `POST /internal/generate-questions` | `QGEN_SERVICE_URL/api/v1/question-generator/generate` | Auto-batches to `<= 3` questions/call, maps `snake_case`, drops invalid/duplicate items |
| `POST /internal/summarize-pdf` | `SUMMARY_SERVICE_URL/api/ai/summarize-pdf` | Translates `camelCase` <-> `snake_case` |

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

