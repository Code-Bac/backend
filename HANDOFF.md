# HANDOFF — Sprint 6 / Defense-Prep Tail (WIP)

> Written 2026-11-17. If the current session's quota ends, another model can continue
> from exactly this state. All context needed is below.

## Repo state

- Working dir: `D:\EELU\Graduation Project\CodeBac\CodeBac.Backend` (branch `main`)
- Last pushed commit: `29cf0a8` (Phase D). **Everything listed under "Uncommitted work" is done but not committed.**
- Test suite state: **22/22 unit green, 92/93 integration green — 1 integration test FAILS (unknown which, see Step 1).**

## Uncommitted work (already complete, verified where noted)

1. **CurriculumSeeder (Sprint 6.1)** — `src/CodeBac.Infrastructure/Persistence/Seeders/`:
   - `CurriculumSeeder.cs` (engine: advisory-locked, idempotent via subject natural key `CurriculumSeeder.SeedSubjectTitleEn = "Computer Science & IT — Secondary 1"`, validates 13 units × 3 lessons, 15 Q/lesson as 5E/5M/5H, 1 visible + 1 hidden test case per exercise, 2 hints)
   - `CurriculumContent*.cs` (4 partial files with the authored content), `SeedModels.cs`
   - **Deleted**: `src/CodeBac.WebApi/Support/DevelopmentDataSeeder.cs` (superseded)
   - `Program.cs` wiring: `Seed:Curriculum=true` config flag forces seed in any environment; Development auto-seeds on empty SUBJECTS. Milestone badges seed in the same pass.
   - ✅ Verified live: wiped Neon derived data, restarted API, seeder produced 1 subject / 13 units / 39 lessons / 585 questions.
2. **Tests (Sprint 6.2)** — `tests/CodeBac.IntegrationTests/CurriculumSeederTests.cs` (full-shape + idempotency, 4 green) and `ConcurrencyRaceTests.cs` (10-parallel submissions = exactly 5 attempts; points dedup under concurrency).
3. **Load tests (Sprint 6.3)** — `tests/load/` (browse.js, dashboard.js, README.md, RESULTS.md). **Already run locally**: 0 failed requests; subjects P95 114 ms ✅; glossary 205 ms / units 337 ms ❌ vs 150 ms target; dashboard 395 ms single-VU ✅ / 566 ms at 25 VU ❌. Root cause recorded in RESULTS.md: Cairo→Frankfurt Neon RTT (~60–90 ms/query); Render `frankfurt` region colocated with Neon should pass. Post-deploy re-run rows pending.
4. **Deployment prep (Sprint 6.4)** — `Dockerfile`, `.dockerignore`, `render.yaml`, `DEPLOYMENT.md` (all authored, reviewed for sanity). `appsettings.json`, `.gitignore`, `README.md`, `HealthController.cs`, `MilestoneBadgeService.cs` also have edits.
5. **Defense artifacts** — `artifacts/openapi.json` (47 paths, OpenAPI 3.0.4) and `artifacts/codebac_final_schema.sql` (46 CREATE TABLEs, idempotent EF script). ✅ Generated.

## Remaining steps (in order)

1. **Find & fix the 1 failing integration test**: `dotnet test tests/CodeBac.IntegrationTests` → look at the `FAIL]` block. Suspects: a test that assumed the old 652-subject DB state (e.g. leaderboard "uniquely high points" assertions, or CurriculumSeederTests conflicting with concurrently-running test factories seeding in parallel), or a race test flake. Do NOT weaken assertions to make it pass — fix the cause.
2. `dotnet test CodeBac.slnx` → must be fully green.
3. **Commit in 3 chunks + push to `origin main`:**
   - a) `feat(sprint-6): curriculum seeder, race tests, seeder idempotency tests` — Seeders/, deleted DevelopmentDataSeeder, Program.cs, appsettings.json, the two new test files, MilestoneBadgeService.cs, HealthController.cs
   - b) `chore(sprint-6): k6 load tests, Dockerfile, render.yaml, deployment guide` — tests/load/, Dockerfile, .dockerignore, render.yaml, DEPLOYMENT.md, README.md, .gitignore
   - c) `chore(defense): final schema script and OpenAPI export` — artifacts/
   - Note: `.zcode/` is untracked local config — leave out or gitignore it.
4. **Update `docs/CodeBac_Backend_Master_Checklist.md`**: mark Sprint 6 items (seed script ✅, load tests ✅ with results, pool tuning documented ✅, deployment prep ✅ / deploy itself pending user), summary table Phase 1 → ~100% except pilot.
5. **Post-deploy (user does the actual Render deploy)**: re-run `tests/load/*.js` against the Render URL (needs a confirmed student JWT; see tests/load/README.md), append rows to RESULTS.md. Runner service (`Runner:BaseUrl`) must exist for exercises in production — local execution is refused outside Development by design.
6. **Demo DB note**: the Neon DB was cleaned of ~652 test-subjects on 2026-11-16 (kept users/identity; curriculum reseeded). The load-test student is `loadtest.student@codebac.org` / `LoadTest123!` (confirmed). Integration tests will re-pollute the DB with junk subjects — before the defense demo, re-run the cleanup SQL from git history (commit a's TempDbCleanup was removed; recreate from this file's description: delete all rows from domain tables in FK order — see code in git history if needed) and let the seeder re-run.

## Environment facts

- k6 v2.4.0 installed; API runs at `http://localhost:5118` via `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/CodeBac.WebApi` (seeds on startup when SUBJECTS empty)
- Connection string + JWT key live in user-secrets; `.env.local` holds Neon creds (gitignored — rotate that password before pilot)
- Conventions to preserve: points dedup via `UNIQUE(student_id, reason)` + `ON CONFLICT DO NOTHING`; advisory locks `hashtext(...)`; ProblemDetails with `title = ERROR_CODE`; Cairo timezone logic; Arabic-first seed content
