# CodeBac Backend

RESTful API, sandboxed Python execution runner, and unified AI gateway for **CodeBac** — an adaptive, Arabic-first Computer Science & IT learning platform aligned with the Egyptian Secondary-1 curriculum.

---

## Architecture

CodeBac runs as **three deployable services** defined in [`render.yaml`](render.yaml) (backed by Neon PostgreSQL):

```mermaid
flowchart LR
    Client["Web Frontend (Vercel)"] --> API["CodeBac.WebApi<br/>.NET 10 · :5118"]
    API --> DB[("PostgreSQL 16<br/>(Neon)")]
    API --> Runner["runner/<br/>FastAPI Sandbox · :8100"]
    API --> Gateway["ai-gateway/<br/>FastAPI Adapter · :8200"]
    Gateway --> Tutor["RAG Tutor"]
    Gateway --> Review["Code Review & Hints"]
    Gateway --> Summary["PDF Summary"]
    Gateway --> QGen["Question Generator / LLM"]
```

- **`CodeBac.WebApi`** — Core business logic, authentication, RBAC, curriculum delivery, assessments, gamification, community, parent portal, admin CMS, and editorial review.
- **`runner/`** — Isolated FastAPI service that executes student Python submissions with Linux namespace isolation (`unshare --net`), `RLIMIT` caps, and wall-clock timeouts.
- **`ai-gateway/`** — Unified FastAPI adapter isolating the backend from upstream AI services (`tutor`, `code-review`, `hint`, `summarize-pdf`, `generate-questions`) with shared-secret auth (`X-Internal-Key`) and structured error/timeout handling.

### Clean Architecture Layering (`src/`)

```text
CodeBac.Domain  ←  CodeBac.Application  ←  CodeBac.Infrastructure  ←  CodeBac.WebApi
```

- **Domain:** Entities, enums, and core business rules with zero framework dependencies.
- **Application:** DTOs, service interfaces, options, validators (`FluentValidation`), and shared helpers.
- **Infrastructure:** EF Core 10 + Npgsql persistence, migrations, curriculum seeder, ASP.NET Core Identity, HTTP clients (`Polly`), and background workers.
- **WebApi:** Versioned REST controllers (`/api/v1/*`), middleware (correlation ID, RFC 7807 `ProblemDetails`), JWT auth, rate limiting, and OpenAPI/Swagger.

---

## Core Backend Modules

| Module | Capabilities | Primary Roles |
|---|---|---|
| **Auth & Users** | Registration, email verification, JWT access tokens + HTTP-only refresh cookies, password reset/change, RBAC, account anonymization (`DELETE /api/v1/users/me`) | All |
| **Curriculum & Glossary** | Subjects, 13 units, 39 lessons, textbook references, Arabic-normalized search, 65 bilingual glossary terms | Student |
| **Coding Exercises & Sandbox** | 5-attempt quota with heartbeat execution leases, visible/hidden tests via `runner/`, Socratic hints, async & on-demand AI code review | Student |
| **Adaptive Quizzes & Mock Exams** | Difficulty-tiered sampling (`Easy`/`Medium`/`Hard`), attempt timers with grace periods, `Highest`/`Latest` score policies | Student |
| **Progress & Gamification** | Lesson mastery tracking, weak-topic analytics, recommendations, Cairo-timezone streaks, idempotent points ledger, milestone badges, all-time & weekly leaderboards | Student |
| **Community & Parent Portal** | Q&A posts, answers, best-answer marking, moderation, parent linking codes, and child progress dashboards | Student, Parent, Admin |
| **Admin CMS & Editorial Review** | Content CRUD + soft delete/restore, `Draft → PendingReview → Approve / Reject / Request Changes` workflow, audit logs, AI summary & question generation | Reviewer, Admin |

---

## Technology Stack

- **Backend API:** .NET 10, ASP.NET Core Web API, C#
- **Database:** PostgreSQL 16 (Neon Serverless), Entity Framework Core 10 (Npgsql)
- **Auth & Resilience:** ASP.NET Core Identity, JWT Bearer, FluentValidation, Polly, Serilog, Swashbuckle OpenAPI
- **Companion Services:** Python 3.12+, FastAPI, Linux `unshare` & resource limits (`runner/`), OpenAI-compatible LLM integration (`ai-gateway/`)
- **Testing & Ops:** xUnit, `WebApplicationFactory`, pytest, k6, GitHub Actions CI, Docker, Render

---

## Repository Structure

```text
CodeBac.Backend/
├── .github/workflows/
│   └── ci.yml                   # Build, CVE scan, EF/OpenAPI drift checks, .NET & Python tests
├── src/
│   ├── CodeBac.Domain/          # Common base types, entities, enums
│   ├── CodeBac.Application/     # Common helpers, DTOs, interfaces, options, services, validators
│   ├── CodeBac.Infrastructure/  # Persistence, migrations, seeders, identity, HTTP clients, jobs
│   └── CodeBac.WebApi/          # Controllers, extensions, middleware, configuration
├── ai-gateway/                  # Unified FastAPI adapter for AI services (:8200)
│   ├── main.py                  # Gateway routes & internal health aggregation
│   ├── config.py                # Environment & timeout configuration
│   ├── translators.py           # Request/response contract translators
│   ├── qgen_llm.py              # OpenAI-compatible question generator
│   ├── tests/                   # pytest suite
│   ├── Dockerfile
│   └── README.md
├── runner/                      # Sandboxed Python code execution service (:8100)
│   ├── main.py                  # FastAPI /run & /health endpoints
│   ├── sandbox.py               # Process isolation, rlimits, output caps
│   ├── tests/                   # pytest suite
│   ├── Dockerfile
│   └── README.md
├── scripts/
│   ├── run-dev.ps1              # Launches local AI stack, optional runner & WebApi together
│   ├── run-ai-stack.ps1         # Launches local AI microservices + gateway
│   ├── smoke-test-ai.ps1        # Live end-to-end AI smoke tests
│   ├── smoke-test-deploy.{sh,ps1} # Post-deploy API, runner & CORS smoke tests
│   └── generate-schema-artifact.{sh,ps1} # Deterministic DDL regeneration & drift check
├── tests/
│   ├── CodeBac.Domain.Tests/    # Domain unit tests (xUnit)
│   ├── CodeBac.IntegrationTests/# API & DB integration tests (xUnit + isolated PostgreSQL)
│   └── load/                    # k6 scenarios (browse, dashboard, student, parent, admin)
├── artifacts/
│   ├── openapi.json             # Committed OpenAPI 3.0 contract (CI drift-checked)
│   ├── codebac_final_schema.sql # Idempotent EF Core DDL schema (CI drift-checked)
│   ├── traceability-matrix.md   # Requirements-to-endpoint-to-test matrix
│   ├── ai-contract/README.md    # Backend ↔ AI Gateway contract specification
│   └── security/cve-scan.md     # Dependency vulnerability scan record
├── CodeBac.slnx                 # .NET solution file
├── Dockerfile                   # Multi-stage production container build for WebApi
├── render.yaml                  # Render Blueprint (codebac-api, codebac-runner, codebac-ai-gateway)
├── DEPLOYMENT.md                # Production deployment, secrets, CORS & DB reset guide
├── coverage.runsettings         # Code coverage configuration
└── .env.local.example           # Sample local environment variables
```

---

## Getting Started (Local Development)

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [PostgreSQL 16](https://www.postgresql.org/) (local instance, Docker, or [Neon](https://neon.tech/))
- [Python 3.12+](https://www.python.org/) (for `runner/` and `ai-gateway/`)

### 1. Configure Secrets

Use .NET Secret Manager (never commit real secrets). See [`.env.local.example`](.env.local.example) for environment variable names.

```bash
dotnet user-secrets set "ConnectionStrings:Neon" "<your-postgres-connection-string>" --project src/CodeBac.WebApi
dotnet user-secrets set "Jwt:Key" "<64+-char-random-secret>" --project src/CodeBac.WebApi
```

### 2. Run the Full Local Stack (Recommended)

Launch the AI microservices, AI Gateway (`:8200`), and Web API (`:5118`) together in one command:

```powershell
.\scripts\run-dev.ps1
```

Common flags: `-SkipAi` (API only), `-SkipSummary` (skip PDF summary service), `-WithRunner` (also start the FastAPI runner on `:8100`), `-ApiInNewWindow`, `-DryRun`.

### 3. Run Services Individually

```bash
dotnet run --project src/CodeBac.WebApi --launch-profile http
```

- API Base URL: `http://localhost:5118`
- Swagger UI (Development only): `http://localhost:5118/swagger`
- Health Check: `http://localhost:5118/health`

```powershell
# Sandboxed Python runner (port 8100)
cd runner
pip install -r requirements.txt
python -m uvicorn main:app --host 127.0.0.1 --port 8100

# Local AI microservice stack + unified gateway (port 8200)
.\scripts\run-ai-stack.ps1
```

### Curriculum Seeding

`CurriculumSeeder` is advisory-locked and idempotent, seeding the Secondary-1 baseline: **1 subject, 13 units, 39 lessons, 39 coding exercises, 585 tiered questions, 65 bilingual glossary terms, and 4 milestone badges**.

- **Development:** runs automatically when `SUBJECTS` is empty.
- **Production:** enabled via `Seed__Curriculum=true`.

---

## Testing & Verification

### Unit Tests

```bash
dotnet test tests/CodeBac.Domain.Tests/CodeBac.Domain.Tests.csproj
```

### Integration Tests (Isolated PostgreSQL Required)

Integration tests **refuse to run** unless `CODEBAC_TEST_CONNECTION` points to an isolated database (distinct from `ConnectionStrings:Neon` / `CODEBAC_DEMO_CONNECTION`).

```powershell
# PowerShell
$env:CODEBAC_TEST_CONNECTION = "Host=localhost;Port=5432;Database=codebac_test;Username=postgres;Password=postgres"
dotnet test tests/CodeBac.IntegrationTests/CodeBac.IntegrationTests.csproj
```

```bash
# Bash
export CODEBAC_TEST_CONNECTION="Host=localhost;Port=5432;Database=codebac_test;Username=postgres;Password=postgres"
dotnet test tests/CodeBac.IntegrationTests/CodeBac.IntegrationTests.csproj
```

### Python Test Suites

Run the two Python suites separately (both expose a `main` module, matching CI):

```bash
python -m pytest runner/tests/ -q
python -m pytest ai-gateway/tests/ -q
```

### Smoke & Load Tests

```powershell
# Live local/remote AI end-to-end smoke test
.\scripts\smoke-test-ai.ps1 -BaseUrl http://127.0.0.1:5118 -GatewayUrl http://127.0.0.1:8200

# Post-deployment API, runner & Vercel CORS smoke test
.\scripts\smoke-test-deploy.ps1 -BaseUrl https://<api>.onrender.com -RunnerUrl https://<runner>.onrender.com

# k6 load tests (browse, dashboard, student_flow, parent_flow, admin_flow)
k6 run -e BASE_URL=https://<api>.onrender.com -e TOKEN=<jwt> tests/load/browse.js
```

---

## Documentation & Artifacts

| Document | Description |
|---|---|
| [`DEPLOYMENT.md`](DEPLOYMENT.md) | Render Blueprint setup, Neon pooling, secrets, CORS, and demo DB reset |
| [`artifacts/openapi.json`](artifacts/openapi.json) | OpenAPI 3.0 specification (CI drift-checked against live Swagger) |
| [`artifacts/codebac_final_schema.sql`](artifacts/codebac_final_schema.sql) | Idempotent DDL script for all EF Core migrations |
| [`artifacts/traceability-matrix.md`](artifacts/traceability-matrix.md) | Requirements-to-endpoints-to-tests traceability matrix |
| [`artifacts/ai-contract/README.md`](artifacts/ai-contract/README.md) | Backend ↔ AI Gateway HTTP/JSON contract |
| [`ai-gateway/README.md`](ai-gateway/README.md) | AI Gateway endpoints, config precedence, and PDF allowlist |
| [`runner/README.md`](runner/README.md) | Sandbox security model, limits, and runner contract |
| [`tests/load/RESULTS.md`](tests/load/RESULTS.md) | Local baseline & post-deploy k6 latency targets and results |
