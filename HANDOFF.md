# HANDOFF — Sprint 6 / Defense-Prep Tail (COMPLETE except pilot deploy)

> Written 2026-11-17, updated same day after completion. The Sprint 6 work below is
> **committed and pushed** (commits f060052, 654b3b9, 3ee21c3, 2117e31 on main).
> Test suite: **115/115 green** (22 unit + 93 integration).

## Repo state

- Working dir: `D:\EELU\Graduation Project\CodeBac\CodeBac.Backend` (branch `main`)
- Last pushed commit: `2117e31`. Working tree clean (only untracked `.zcode/` local config).
- docs/ is gitignored by repo convention — master checklist updates live only on disk.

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

## Steps completed (2026-11-17)

1. ✅ Fixed the flaky leaderboard test (leftover int-point champions from earlier runs; now asserts ordering behaviour + int.MaxValue champion) — suite 115/115.
2. ✅ Full suite green.
3. ✅ Committed in 4 chunks and pushed: f060052 (seeder + tests), 654b3b9 (load/deploy), 3ee21c3 (artifacts + handoff), 2117e31 (remove old sample seeder).
4. ✅ Master checklist updated on disk (docs/ is gitignored — do not try to commit it).

## Remaining (all require the user, not code)

1. **Render deploy** (user account): follow DEPLOYMENT.md — Docker web service, region `frankfurt` (co-located with Neon), env vars per render.yaml. A sandboxed Python runner service at `Runner:BaseUrl` is required for exercises in production (local execution refused by design).
2. **Post-deploy load re-run**: run tests/load/*.js against the Render URL (confirmed student JWT needed; see tests/load/README.md), append rows to RESULTS.md.
3. **Pilot/CORS verification** with the Vercel frontend.
4. **Neon password rotation** (the one in .env.local predates everything).
5. **Demo DB hygiene**: integration tests re-pollute Neon with junk subjects. Before the defense demo, wipe domain tables in FK order (keep USERS/roles/REFRESH_TOKENS/BADGES; delete children-first: EXERCISE_SUBMISSIONS→EXERCISE_TEST_CASES→HINTS→EXERCISES, QUIZ_ANSWERS→QUIZ_ATTEMPTS→MOCK_EXAM_ANSWERS→MOCK_EXAM_ATTEMPTS→QUIZ_QUESTIONS→QUIZZES→MOCK_EXAM_QUESTIONS→MOCK_EXAMS→QUESTIONS, PROGRESS, LEARNING_RECOMMENDATIONS, LESSON_GLOSSARY_TERMS→GLOSSARY_TERMS→LEARNING_RESOURCES→SUMMARIES→LESSONS→UNITS→SUBJECTS, POINTS_TRANSACTIONS, STUDENT_BADGES, STREAKS, AI_INTERACTIONS, COMMUNITY_ANSWERS→COMMUNITY_POSTS, CONTENT_REVIEWS→CONTENT_REVISIONS, AUDIT_LOGS) and restart the API in Development so the seeder re-runs. Load-test student: loadtest.student@codebac.org / LoadTest123! (confirmed).

## Environment facts

- k6 v2.4.0 installed; API runs at `http://localhost:5118` via `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/CodeBac.WebApi` (seeds on startup when SUBJECTS empty)
- Connection string + JWT key live in user-secrets; `.env.local` holds Neon creds (gitignored — rotate that password before pilot)
- Conventions to preserve: points dedup via `UNIQUE(student_id, reason)` + `ON CONFLICT DO NOTHING`; advisory locks `hashtext(...)`; ProblemDetails with `title = ERROR_CODE`; Cairo timezone logic; Arabic-first seed content
