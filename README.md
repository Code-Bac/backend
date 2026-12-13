# CodeBac Backend

Core RESTful API and execution engine for **CodeBac**, an adaptive Arabic-first learning platform aligned with the Egyptian Secondary-1 Computer Science and IT curriculum.

---

## Overview

CodeBac Backend provides the core services for student learning, assessment, gamification, and code evaluation. The system is engineered around Clean Architecture principles using ASP.NET Core (.NET 10) and PostgreSQL, coupled with an isolated Python execution runner for evaluating student submissions.

---

## Technology Stack

- **Runtime & Framework:** .NET 10, ASP.NET Core Web API (C# 13)
- **Database & Persistence:** PostgreSQL (Neon Serverless), Entity Framework Core 10 (Npgsql)
- **Authentication & Security:** ASP.NET Core Identity, JWT Bearer tokens, HTTP-only refresh cookies, rate limiting
- **Code Execution Engine:** FastAPI, Python 3.12+, Linux namespace isolation (`unshare`), resource limits
- **Testing & Verification:** xUnit, `WebApplicationFactory`, pytest, k6 load testing
- **Containerization & Deployment:** Docker, Render, Neon PostgreSQL

---

## Solution Structure

```
CodeBac.Backend/
├── src/
│   ├── CodeBac.Domain/          # Core domain entities, aggregate roots, specifications, and business rules
│   ├── CodeBac.Application/     # Application logic, service abstractions, DTOs, and validation
│   ├── CodeBac.Infrastructure/  # EF Core persistence, Neon DB integration, security, and curriculum seeder
│   └── CodeBac.WebApi/          # API controllers, middleware, JWT auth, rate limiting, and OpenAPI
├── runner/                      # Sandboxed Python code execution service (FastAPI)
├── tests/
│   ├── CodeBac.Domain.Tests/    # Unit tests for domain logic
│   ├── CodeBac.IntegrationTests/# End-to-end API integration tests using isolated PostgreSQL
│   └── load/                    # k6 performance and stress test scenarios
├── artifacts/                   # Generated schema DDL and OpenAPI 3.0 contract specifications
├── DEPLOYMENT.md                # Production deployment guide for Render and Neon
└── Dockerfile                   # Multi-stage production container build
```

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [PostgreSQL](https://www.postgresql.org/) (local instance or [Neon](https://neon.tech/))
- [Python 3.12+](https://www.python.org/) (required for running the sandbox runner locally)

### 1. Configure Secrets

Configure development credentials using .NET Secret Manager (avoid committing sensitive keys):

```bash
# Set PostgreSQL connection string
dotnet user-secrets set "ConnectionStrings:Neon" "<your-neon-or-postgres-connection-string>" --project src/CodeBac.WebApi

# Set JWT secret key (must be 64+ random characters)
dotnet user-secrets set "Jwt:Key" "<your-secure-jwt-secret-key>" --project src/CodeBac.WebApi
```

### 2. Run the Web API

```bash
dotnet run --project src/CodeBac.WebApi --launch-profile http
```

Once started:
- API Base URL: `http://localhost:5118`
- Interactive Swagger UI: `http://localhost:5118/swagger`

### 3. Run the Sandboxed Execution Runner (Optional for Local Coding Exercises)

For testing automated coding exercise submissions in development:

```bash
cd runner
pip install -r requirements.txt
uvicorn main:app --host 0.0.0.0 --port 8199
```

---

## Curriculum Seeding

The platform includes an automated, idempotent curriculum authoring engine (`CurriculumSeeder`):

- **Scope:** Full Egyptian Secondary-1 curriculum encompassing 13 units, 39 lessons, 39 coding exercises, 585 tiered questions (5 Easy / 5 Medium / 5 Hard per lesson), lesson quizzes, 65 bilingual glossary terms, and milestone badges.
- **Execution:**
  - In `Development` environment: runs automatically when the subjects table is empty.
  - In `Production`: executed conditionally by setting `Seed__Curriculum=true`.
- **Integrity:** Protected by PostgreSQL advisory locks and natural key matching to guarantee safe, idempotent execution.

---

## Testing

### Integration & Unit Tests

Run the test suite across all projects:

```bash
dotnet test
```

#### Test Database Isolation

Integration tests run against a real PostgreSQL instance and **refuse to start** unless `CODEBAC_TEST_CONNECTION` is set to an isolated database (distinct from `CODEBAC_DEMO_CONNECTION` and `ConnectionStrings:Neon`). Copy [`.env.local.example`](.env.local.example) to `.env.local` (gitignored) for local environment setup:

```powershell
# PowerShell (isolated local Postgres / Docker container)
$env:CODEBAC_TEST_CONNECTION = "Host=localhost;Port=5432;Database=codebac_test;Username=postgres;Password=postgres"
dotnet test
```

```bash
# Bash
export CODEBAC_TEST_CONNECTION="Host=localhost;Port=5432;Database=codebac_test;Username=postgres;Password=postgres"
dotnet test
```

#### Demo Database Reset & Seed Reproduction

To reset the demo database cleanly and reproduce the Secondary-1 seed (13 units, 39 lessons, 39 exercises, 585 questions, 65 glossary terms, 4 milestone badges, and 4 Identity roles):

1. Take a `pg_dump -Fc` backup first (see [`DEPLOYMENT.md`](DEPLOYMENT.md#4-neon-password-rotation--demo-db-reset-do-this-before-the-defense)).
2. Wipe domain tables in FK order (or recreate a clean Neon branch) and apply migrations:
   ```bash
   dotnet ef database update --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi --connection "<DEMO_CONNECTION>"
   ```
3. Boot the API once with `Seed__Curriculum=true` (or in `Development` when `SUBJECTS` is empty) and verify `/health` plus counts (`1` subject, `13` units, `39` lessons, `585` questions, `65` glossary terms).

### Sandbox Runner Tests

```bash
cd runner
pytest
```

### Performance & Load Testing

Load test scenarios are defined with k6 in `tests/load/`:

```bash
k6 run tests/load/browse.js
k6 run tests/load/dashboard.js
```

Benchmark targets and recorded results are documented in [`tests/load/RESULTS.md`](tests/load/RESULTS.md).

---

## Project Documentation & Artifacts

- **API Specification:** [`artifacts/openapi.json`](artifacts/openapi.json) — Full OpenAPI 3.0 specification
- **Database Schema:** [`artifacts/codebac_final_schema.sql`](artifacts/codebac_final_schema.sql) — Idempotent DDL migration script
- **Production Deployment:** [`DEPLOYMENT.md`](DEPLOYMENT.md) — Production setup, Render blueprints, CORS, and secret configuration
- **Execution Runner:** [`runner/README.md`](runner/README.md) — Security model, sandbox containment, and API contract
