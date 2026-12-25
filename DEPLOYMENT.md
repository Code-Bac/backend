# CodeBac Backend — Deployment Guide

Production target: **Render** (Docker web service) + **Neon** (PostgreSQL) +
**Vercel** (frontend). This document covers the one-time setup, secrets, CORS
verification, cold-start behaviour and the defense artifacts.

---

## 0. Prerequisites

- Render account and this repository connected to GitHub.
- Neon project (already used for development) and its **pooled** connection string.
- A sandboxed Python runner service exposing `POST /run` (the API refuses in-process
  execution outside Development — see §5).
- `Docker` (optional, for a local image smoke test) and the .NET 10 SDK.

---

## 1. Connection string (Neon + pool tuning)

Use the Neon **pooled** endpoint (`...-pooler...`) for the web service. Npgsql pool
keywords are appended to the normal connection string:

```text
Host=ep-<your-endpoint>-pooler.<region>.aws.neon.tech;
Database=neondb;
Username=neondb_owner;
Password=<rotated-password>;
SslMode=Require;
Trust Server Certificate=true;
MaxPoolSize=20;
MinPoolSize=2;
ConnectionIdleLifetime=15;
```

Why these values:

| Key | Value | Reason |
|---|---|---|
| `MaxPoolSize` | 20 | Render free CPU cannot drive more concurrent Npgsql connections; Neon also limits them per branch. |
| `MinPoolSize` | 2 | Keeps two warm connections so a cold Render instance avoids a full TLS handshake on every first request. |
| `ConnectionIdleLifetime` | 15 | Neon closes idle server connections; 15 s keeps the pool aligned and avoids "connection reset" churn. |

### Local development (user-secrets)

Never put real credentials in `appsettings.json`. Update the active `Neon` secret:

```powershell
dotnet user-secrets set "ConnectionStrings:Neon" `
  "Host=...;Database=neondb;Username=neondb_owner;Password=...;SslMode=Require;Trust Server Certificate=true;MaxPoolSize=20;MinPoolSize=2;ConnectionIdleLifetime=15;" `
  --project src/CodeBac.WebApi
```

`appsettings.Local.json` sets `"DatabaseProvider": "Neon"`, which selects that
connection string for local development. Integration tests require
`CODEBAC_TEST_CONNECTION` to point at an isolated database and refuse to run against
`ConnectionStrings:Neon` / `CODEBAC_DEMO_CONNECTION`.

---

## 2. Deploy on Render

1. Push the repository (the blueprint file is `render.yaml`).
2. Render Dashboard → **New → Blueprint** → select the repository.
3. Fill the `sync: false` secrets when prompted:

   | Variable | Value |
   |---|---|
   | `ConnectionStrings__DefaultConnection` | Neon pooled string from §1 |
   | `Jwt__Key` | 64+ random characters (`openssl rand -base64 48`) — must be **different** from the local dev key |
   | `Runner__BaseUrl` | `https://codebac-runner.onrender.com` (sandboxed Python service) |
   | `Runner__InternalKey` | Shared 32+ char secret matching `RUNNER_INTERNAL_KEY` on `codebac-runner` |
   | `AiService__BaseUrl` | `https://<codebac-ai-host>` (external RAG Tutor service; optional — tutor degrades to `503` if unset) |
   | `AiService__InternalKey` | Shared secret matching `codebac-ai`'s `X-Internal-Key` (optional) |
   | `RUNNER_INTERNAL_KEY` (`codebac-runner`) | Same secret as `Runner__InternalKey` on `codebac-api` |

4. Deploy. Render builds `Dockerfile` and `runner/Dockerfile` (both ship container
   `HEALTHCHECK` probes on `/health`) and probes `GET /health` (also exposed as
   `/api/v1/health`).
5. First boot applies pending EF Core migrations automatically because
   `Database__AutoMigrate=true` (opt-in; `false` by default in `appsettings.json`)
   and then runs `CurriculumSeeder` because `Seed__Curriculum=true`:
   - creates the 13-unit / 39-lesson curriculum, 585 questions, 39 quizzes, 65 glossary
     terms and 4 milestone badges;
   - is idempotent — subsequent deploys/restarts skip the content by subject title.
6. Verify with the automated post-deploy smoke test (health, runner health, Vercel
   CORS preflight, optional registration, login, one lesson read, one code run):

   ```bash
   BASE_URL=https://<service>.onrender.com \
   RUNNER_URL=https://<runner>.onrender.com \
   SMOKE_EMAIL=student@example.com \
   SMOKE_PASSWORD='<confirmed-student-password>' \
   SMOKE_TEST_REGISTER=1 \
   ./scripts/smoke-test-deploy.sh
   ```

   PowerShell:

   ```powershell
   .\scripts\smoke-test-deploy.ps1 `
     -BaseUrl https://<service>.onrender.com `
     -RunnerUrl https://<runner>.onrender.com `
     -Email student@example.com `
     -Password '<confirmed-student-password>' `
     -TestRegister
   ```

   Swagger is intentionally **Development-only** and will 404 in production.
   The committed contract is `artifacts/openapi.json`.

### Cold starts (free plan)

Render free web services spin down after ~15 minutes without traffic. The next
request can take 20–60 s while the container starts and reconnects to Neon. Options:

- Accept it for the defense and open the site 2–3 minutes before presenting.
- Register a free uptime pinger (e.g. cron-job.org / UptimeRobot) against
  `https://<service>.onrender.com/health` every 10 minutes.
- Upgrade the service plan to remove the spin-down.

---

## 3. Vercel CORS verification

The API allows exactly the origins in `Cors:AllowedOrigins` with credentials
(`Authorization` header + refresh cookie). Production origin is
`https://codebac.vercel.app` (already in `render.yaml`).

Verify a preflight from the deployed API:

```bash
curl -i -X OPTIONS "https://<service>.onrender.com/api/v1/subjects" \
  -H "Origin: https://codebac.vercel.app" \
  -H "Access-Control-Request-Method: GET" \
  -H "Access-Control-Request-Headers: authorization"
```

Expect `204`/`200` with:

```text
Access-Control-Allow-Origin: https://codebac.vercel.app
Access-Control-Allow-Credentials: true
```

If the frontend uses a preview domain (`https://<project>-git-<branch>.vercel.app`),
add it as `Cors__AllowedOrigins__3` in Render. Do **not** use `*` — it is illegal
with `AllowCredentials()`.

Browser check: open DevTools → Network on the Vercel site, confirm no CORS errors and
that `/api/v1/auth/login` sets the `refresh_token` cookie (`Secure; SameSite=None`).

---

## 4. Neon password rotation & demo DB reset (do this before the defense)

The earlier credential in `.env.local` / local secrets must be rotated before pilot/defense:

1. Neon Console → Project → **Roles** → `neondb_owner` → **Reset password**.
2. Update the Render secret `ConnectionStrings__DefaultConnection`.
3. Update local user-secrets (`dotnet user-secrets set "ConnectionStrings:Neon" "<new-conn>" --project src/CodeBac.WebApi`) and your local gitignored `.env.local` (based on `.env.local.example`).
4. Redeploy and confirm `/health` + a login round-trip.
5. Revoke old Render env values; never commit the new password.

### Demo database reset & seed reproduction

Never run integration tests against the demo database (`TestConfiguration` requires `CODEBAC_TEST_CONNECTION` and blocks matching `ConnectionStrings:Neon` / `CODEBAC_DEMO_CONNECTION`). To reset the demo database and reproduce the clean curriculum seed:

1. Take a custom-format backup outside the repo (`pg_dump -Fc --no-owner --no-acl "<UNPOOLED_NEON_URI>" -f backup.dump`) or create a Neon snapshot branch.
2. Clear derived tables in FK order (keeping `USERS`/`AspNetRoles`/`REFRESH_TOKENS`/`BADGES` if preserving accounts, or starting from a fresh branch):
   `EXERCISE_SUBMISSIONS` → `EXERCISE_TEST_CASES` → `HINTS` → `EXERCISES`, `QUIZ_ANSWERS` → `QUIZ_ATTEMPTS` → `MOCK_EXAM_ANSWERS` → `MOCK_EXAM_ATTEMPTS` → `QUIZ_QUESTIONS` → `QUIZZES` → `MOCK_EXAM_QUESTIONS` → `MOCK_EXAMS` → `QUESTIONS`, `PROGRESS`, `LEARNING_RECOMMENDATIONS`, `LESSON_GLOSSARY_TERMS` → `GLOSSARY_TERMS` → `LEARNING_RESOURCES` → `SUMMARIES` → `LESSONS` → `UNITS` → `SUBJECTS`, `POINTS_TRANSACTIONS`, `STUDENT_BADGES`, `STREAKS`, `AI_INTERACTIONS`, `CONTENT_REVIEWS` → `CONTENT_REVISIONS`, `COMMUNITY_ANSWERS` → `COMMUNITY_POSTS`, `AUDIT_LOGS`.
3. Run `dotnet ef database update --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi --connection "<DEMO_CONNECTION>"`.
4. Start the API once with `Seed__Curriculum=true` (`ASPNETCORE_ENVIRONMENT=Development` also seeds when `SUBJECTS` is empty) and smoke-test `/health` + `GET /api/v1/subjects` (expects 1 subject, 13 units, 39 lessons, 585 questions, 65 glossary terms).

---

## 5. Code runner in production

`CodeRunnerClient` refuses the local (in-process) execution path outside
Development — it is an RCE vector. The runner service is included in this repository
under `runner/` and deployed via the same `render.yaml` blueprint as a separate
Docker service (`codebac-runner`).

### How it is wired

| Side | Config key | Value |
|---|---|---|
| API (`codebac-api`) | `Runner__BaseUrl` | `https://codebac-runner.onrender.com` (Render assigns this after first deploy) |
| API (`codebac-api`) | `Runner__InternalKey` | Random 32+ char secret — must match the runner's key |
| Runner (`codebac-runner`) | `RUNNER_INTERNAL_KEY` | Same secret as above |
| Runner (`codebac-runner`) | `SANDBOX_STRICT` | `1` (fail closed if `unshare` is unavailable) |

The API's `HttpClient` sends `X-Internal-Key: <Runner:InternalKey>` with every
`POST /run` request; the runner rejects requests with the wrong or missing key with
`401`.

### Isolation layers (defence-in-depth)

| Layer | Mechanism |
|---|---|
| Network | `unshare --net` — student process has no network interfaces |
| Privileges | `setpriv --reuid nobody` — unprivileged execution |
| CPU | `RLIMIT_CPU` = requested timeout + wall-clock kill of the process group |
| Memory | `RLIMIT_AS` = 256 MB |
| Disk | `RLIMIT_FSIZE` = 1 MB; unique temp dir per run, deleted after |
| Interpreter | `python -I` — no site-packages, no user paths |
| Throughput | Semaphore (2 concurrent runs); excess requests → 429 immediately |

### Deploy steps

1. `render.yaml` already defines `codebac-runner` — the Blueprint deploy in §2
   creates both services in one click.
2. After the first deploy Render shows the runner's URL. Copy it into the API
   service's `Runner__BaseUrl` environment variable (Render dashboard → codebac-api
   → Environment).
3. Generate a shared secret and set it on **both** services:
   ```bash
   openssl rand -base64 32
   # → paste as Runner__InternalKey (codebac-api) and RUNNER_INTERNAL_KEY (codebac-runner)
   ```
4. Trigger a manual redeploy of `codebac-api` so it picks up `Runner__BaseUrl`.
5. Smoke test:
   ```bash
   curl -s https://codebac-runner.onrender.com/health
   # {"status":"healthy"}

   curl -s -X POST https://codebac-runner.onrender.com/run \
     -H "Content-Type: application/json" \
     -H "X-Internal-Key: <your-key>" \
     -d '{"language":"python","code":"print(1+1)","timeoutSeconds":5}'
   # {"success":true,"executionStatus":"Success","exitCode":0,"stdout":"2\n",...}
   ```
6. End-to-end: submit a code exercise via the API and confirm `executionStatus`
   comes back (not `503 RUNNER_UNAVAILABLE`).

### Local development

Point your user-secrets at a local runner instance:
```bash
# In one terminal (WSL or Linux):
cd runner && pip install -r requirements.txt
RUNNER_INTERNAL_KEY=dev-key uvicorn main:app --port 8100

# In appsettings.Local.json (or user-secrets):
# "Runner": { "BaseUrl": "http://localhost:8100", "InternalKey": "dev-key" }
```
On Windows without WSL the namespace/privilege layers are unavailable but the
wall-clock kill and rlimits still apply.

If `Runner__BaseUrl` is not set in Development, `CodeRunnerClient` falls back
to the in-process local executor (no sandbox, Development only). Set
`Runner:UseLocalSandbox: true` to force this path explicitly for rapid iteration.

---

## 6. Defense artifacts

Committed under `artifacts/` (the repo `.gitignore` explicitly re-includes it):

| File | Purpose |
|---|---|
| `codebac_final_schema.sql` | Idempotent DDL for every EF Core migration (all tables, indexes, constraints, extensions) |
| `openapi.json` | Swagger/OpenAPI contract of the deployed API surface (checked for drift in CI) |
| `traceability-matrix.md` | Requirement-to-implementation-to-test traceability matrix |

### Regenerate & diff-check the schema artifact

Use the cross-platform generation scripts (which emit deterministic UTF-8 without BOM and LF line endings):

```bash
# Linux / macOS / CI — regenerate from EF Core migration history
./scripts/generate-schema-artifact.sh

# Verify zero drift against the committed artifact (exits non-zero on diff)
./scripts/generate-schema-artifact.sh --check
```

PowerShell (Windows):

```powershell
# Regenerate artifacts/codebac_final_schema.sql
.\scripts\generate-schema-artifact.ps1

# Verify zero drift
.\scripts\generate-schema-artifact.ps1 -Check
```

To verify that `artifacts/codebac_final_schema.sql` applies cleanly (and idempotently twice) to an empty PostgreSQL database and matches the EF Core migrated schema catalog 1-for-1 (tables, columns, types, nullability, constraints, indexes, and `__EFMigrationsHistory`):

```bash
dotnet test tests/CodeBac.IntegrationTests/CodeBac.IntegrationTests.csproj \
  -c Release \
  --filter "FullyQualifiedName~SchemaArtifactTests.MatchesCleanDatabase"
```

### Regenerate the OpenAPI artifact

```bash
# OpenAPI: Swagger is Development-only, so run locally and copy the document
dotnet run --project src/CodeBac.WebApi --launch-profile http
# in another terminal:
curl -s http://localhost:5118/swagger/v1/swagger.json -o artifacts/openapi.json
```

The schema script is safe to re-run against an existing database (`IF NOT EXISTS`
guards and migration-history checks).

---

## 7. Load tests

See [`tests/load/README.md`](tests/load/README.md). Targets are browse P95 < 150 ms
and dashboard P95 < 400 ms; record each run in
[`tests/load/RESULTS.md`](tests/load/RESULTS.md). Warm the Render instance first.

---

## 8. Local Docker smoke test

```bash
docker build -t codebac-api .
docker run --rm -p 8080:8080 \
  -e ConnectionStrings__DefaultConnection="<neon-pooled-string>" \
  -e Jwt__Key="<64+ random chars>" \
  -e Database__AutoMigrate=true \
  -e Seed__Curriculum=true \
  codebac-api
curl http://localhost:8080/health
```

The image targets `linux/amd64` (Render) and exposes port `8080`.
