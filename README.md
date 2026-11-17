# CodeBac Backend

ASP.NET Core 10 API for **CodeBac**, an adaptive Arabic-first learning platform for the
Egyptian Secondary-1 Computer Science & IT curriculum.

## Stack

- .NET 10 / ASP.NET Core (controllers, JWT + refresh cookies, rate limiting)
- PostgreSQL on Neon + EF Core 10 (Npgsql)
- xUnit integration tests against a real PostgreSQL database
- k6 load tests, Docker, Render blueprint

## Quick start

```bash
# 1. Configure secrets (never commit real values)
dotnet user-secrets set "ConnectionStrings:Neon" "<neon-connection-string>" --project src/CodeBac.WebApi
dotnet user-secrets set "Jwt:Key" "<64+ random characters>" --project src/CodeBac.WebApi

# 2. Run (Development auto-seeds the curriculum when the subject table is empty)
dotnet run --project src/CodeBac.WebApi --launch-profile http
# http://localhost:5118/swagger
```

`appsettings.Local.json` (gitignored) selects `DatabaseProvider: Neon`. See
[`DEPLOYMENT.md`](DEPLOYMENT.md) for the pooled connection string with pool tuning.

## Curriculum seed

`CurriculumSeeder` authors the full Secondary-1 curriculum: **13 units × 3 lessons**,
39 exercises, **585 questions** (5 Easy / 5 Medium / 5 Hard per lesson), 39 lesson
quizzes, 65 bilingual glossary terms and 4 milestone badges.

- Runs automatically in Development.
- Runs in production when `Seed__Curriculum=true` (used by `render.yaml`).
- Idempotent: content is matched by subject title, badges by title, and the whole pass
  is serialized by a PostgreSQL advisory lock.

## Tests

```bash
dotnet build
dotnet test
```

Integration tests use `TestWebApplicationFactory` and the PostgreSQL database from
`appsettings.Local.json`. Because they write real rows, point them at an isolated
database (local `codebac_test` or a Neon branch) with `CODEBAC_TEST_CONNECTION` — every
test host, including the runner-backed one, switches to it. The target database must
already have the schema (`dotnet ef database update --connection "<same string>"`):

```powershell
$env:CODEBAC_TEST_CONNECTION = "Host=localhost;Port=5432;Database=codebac_test;Username=postgres;Password=<password>"
dotnet test
```

Without it they fall back to the configured provider (the demo Neon DB). To skip the
live Neon tests locally, do not configure a connection string —
`NeonDatabaseConnectionTests` self-skips. Runner HTTP tests need Python + uvicorn and
skip themselves when either is missing.

## Defense artifacts & load tests

- [`artifacts/codebac_final_schema.sql`](artifacts/codebac_final_schema.sql) — idempotent DDL
- [`artifacts/openapi.json`](artifacts/openapi.json) — OpenAPI contract
- [`tests/load/README.md`](tests/load/README.md) — k6 scenarios (browse P95 < 150 ms, dashboard P95 < 400 ms)
- [`tests/load/RESULTS.md`](tests/load/RESULTS.md) — recorded runs

## Deployment

Docker → Render, Neon PostgreSQL, Vercel frontend. Full steps, secrets, CORS
verification, cold-start notes and password rotation: [`DEPLOYMENT.md`](DEPLOYMENT.md).
