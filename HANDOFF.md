# HANDOFF — Sprint 6 / Defense-Prep Tail (COMPLETE except pilot deploy)

> Written 2026-11-17, updated 2026-11-18. Sprint 6, the sandboxed-runner tail, the API
> tail, and the community module are **committed and pushed** (f060052, 654b3b9,
> 3ee21c3, 2117e31, 7bd4015, fe3a079, 470edd0, 1e3866c, bd57c7b, 2547e7c, fc39c88,
> 286b744, 5f5e8fb, b4e1d0c, 10e4e7b, plus account-anonymization commit on main).
> Test suite: **123/123 green** (integration); runner pytest: 15 passed, 1 skipped
> (the unshare/namespace case is Linux-only) on pytest 9.0.3.

## Repo state

- Working dir: `D:\EELU\Graduation Project\CodeBac\CodeBac.Backend` (branch `main`)
- `main` is in sync with `origin/main`; working tree clean (only untracked `.zcode/` local config).
- docs/ is gitignored by repo convention — master checklist updates live only on disk.

## Sprint 6 work delivered (committed, verified where noted)

1. **CurriculumSeeder (Sprint 6.1)** — `src/CodeBac.Infrastructure/Persistence/Seeders/`:
   - `CurriculumSeeder.cs` (engine: advisory-locked, idempotent via subject natural key `CurriculumSeeder.SeedSubjectTitleEn = "Computer Science & IT — Secondary 1"`, validates 13 units × 3 lessons, 15 Q/lesson as 5E/5M/5H, 1 visible + 1 hidden test case per exercise, 2 hints)
   - `CurriculumContent*.cs` (4 partial files with the authored content), `SeedModels.cs`
   - **Deleted**: `src/CodeBac.WebApi/Support/DevelopmentDataSeeder.cs` (superseded)
   - `Program.cs` wiring: `Seed:Curriculum=true` config flag forces seed in any environment; Development auto-seeds on empty SUBJECTS. Milestone badges seed in the same pass.
   - ✅ Verified live: wiped Neon derived data, restarted API, seeder produced 1 subject / 13 units / 39 lessons / 585 questions.
2. **Tests (Sprint 6.2)** — `tests/CodeBac.IntegrationTests/CurriculumSeederTests.cs` (full-shape + idempotency, 4 green) and `ConcurrencyRaceTests.cs` (10-parallel submissions = exactly 5 attempts; points dedup under concurrency).
3. **Load tests (Sprint 6.3)** — `tests/load/` (browse.js, dashboard.js, README.md, RESULTS.md). **Already run locally**: 0 failed requests; subjects P95 114 ms ✅; glossary 205 ms / units 337 ms ❌ vs 150 ms target; dashboard 395 ms single-VU ✅ / 566 ms at 25 VU ❌. Root cause recorded in RESULTS.md: Cairo→Frankfurt Neon RTT (~60–90 ms/query); Render `frankfurt` region colocated with Neon should pass. Post-deploy re-run rows pending.
4. **Deployment prep (Sprint 6.4)** — `Dockerfile`, `.dockerignore`, `render.yaml`, `DEPLOYMENT.md` (all authored, reviewed for sanity). `appsettings.json`, `.gitignore`, `README.md`, `HealthController.cs`, `MilestoneBadgeService.cs` also have edits.
5. **Defense artifacts** — `artifacts/openapi.json` (53 paths + DELETE /users/me verb, OpenAPI 3.0.4) and `artifacts/codebac_final_schema.sql` (46 CREATE TABLEs, idempotent EF script). ✅ Generated.

## Sandboxed Python runner (BE-08 production path — DONE)

The API refuses in-process execution outside Development (RCE fix), so production needs a
separate runner. It now exists and is wired end-to-end:

- **Service**: `runner/` — FastAPI `POST /run` + `/health`. Runs student code as `nobody`
  with `unshare --net` (no network), `python -I`, `RLIMIT_CPU/AS/FSIZE`, 64 KB output caps,
  1 MB file cap, whole-process-group wall-clock kill, 2-run semaphore, optional
  `X-Internal-Key` auth. `SANDBOX_STRICT=1` fails closed when `unshare` is missing.
- **C# side**: `CodeRunnerClient` sends `X-Internal-Key` when `Runner:InternalKey` is set.
- **Deploy**: `render.yaml` defines `codebac-runner` (frankfurt, `/health`); `DEPLOYMENT.md §5`
  documents secrets and the curl matrix.
- **Tests**: `runner/tests/test_sandbox.py` (pytest: 15 passed, 1 Linux-only skip) and
  `tests/CodeBac.IntegrationTests/RunnerHttpIntegrationTests.cs` — 7 tests that start a real
  uvicorn on port 8199 and drive API → `CodeRunnerClient` → sandbox; skips gracefully when
  Python/uvicorn is unavailable.

## Steps completed (2026-11-17 → 2026-11-18)

1. ✅ Fixed the flaky leaderboard test (leftover int-point champions from earlier runs; now asserts ordering behaviour + int.MaxValue champion) — suite 115/115 at the time.
2. ✅ Full suite green.
3. ✅ Committed in 4 chunks and pushed: f060052 (seeder + tests), 654b3b9 (load/deploy), 3ee21c3 (artifacts + handoff), 2117e31 (remove old sample seeder).
4. ✅ Master checklist updated on disk (docs/ is gitignored — do not try to commit it).
5. ✅ Sandboxed runner service + render blueprint + DEPLOYMENT §5 — commit 7bd4015.
6. ✅ Runner HTTP end-to-end tests committed — fe3a079.
7. ✅ Leaderboard all-time test made idempotent: it left `int.MaxValue` champions behind and
   later runs tied with them, losing the `CreatedAt` tie-break (rank 3 on the third run).
   The test now resets stale `int.MaxValue` profiles first — commit 470edd0. Suite 122/122.
8. ✅ Test DB isolation: `CODEBAC_TEST_CONNECTION` rebinds `CodeBacDbContext` inside
   `ConfigureTestServices` (an env-var-only override lost to `appsettings.Local.json`), and
   `PhaseDGrowthTests` now disposes its service scopes — commit bd57c7b. Documented in README.
9. ✅ Closed three handbook endpoints that had no implementation — `GET /gamification/points`,
   `GET /gamification/badges`, `GET /progress/summary` — with 3 new integration tests and a
   regenerated `artifacts/openapi.json` (50 paths) — commit 2547e7c. Suite 125/125.
10. ✅ Bumped pytest 8.3.4 → 9.0.3 for CVE-2025-71176 / GHSA-6w46-j5rx-g56g (the moderate
    Dependabot alert); runner suite re-verified in a clean venv — commit fc39c88.
11. ✅ Community module (handbook Module 13): posts list/create, answers, best-answer marking
    (post author only, one best per post), `community-write` rate limit, 12 integration tests
    — commit 5f5e8fb. OpenAPI regenerated to 53 paths — commit 10e4e7b. Suite 137/137.
12. ✅ Badge-test hardening: the leaderboard test stopped inserting a duplicate
    "Platinum Master" title each run; the seeder idempotency test now asserts
    `BadgesAdded == 0` + stable IDs instead of a global count — commit b4e1d0c.
13. ✅ **Account anonymization — `DELETE /api/v1/users/me`** (last handbook endpoint):
    - Policy: keep USERS row + academic records; anonymize PII (domain + Identity rows);
      revoke all refresh tokens; delete parent linking codes + relationships;
      delete community posts/answers; idempotent (repeat call → 204).
    - Files changed: `UsersController.cs` (+UserManager injection + 90-line action),
      `AccountAnonymizationTests.cs` (8 tests covering T1–T8), `artifacts/openapi.json`
      (DELETE verb added to `/api/v1/users/me`).
    - Full suite: **123/123 green** (integration). No migration needed.

## Remaining (all require the user, not code)

**All handbook endpoints are now implemented.** Only deployment tasks remain:

1. **Render deploy** (user account): follow DEPLOYMENT.md — deploy the `codebac-api` and `codebac-runner` services from `render.yaml` in region `frankfurt` (co-located with Neon), then set the secrets. The runner is required for exercises in production (local execution refused by design).
2. **Post-deploy load re-run**: run tests/load/*.js against the Render URL (confirmed student JWT needed; see tests/load/README.md), append rows to RESULTS.md.
3. **Pilot/CORS verification** with the Vercel frontend.
4. **Neon password rotation** (the one in .env.local predates everything).
5. **Demo DB hygiene**: integration tests re-pollute Neon with junk subjects. Before the defense demo, wipe domain tables in FK order (keep USERS/roles/REFRESH_TOKENS/BADGES; delete children-first: EXERCISE_SUBMISSIONS→EXERCISE_TEST_CASES→HINTS→EXERCISES, QUIZ_ANSWERS→QUIZ_ATTEMPTS→MOCK_EXAM_ANSWERS→MOCK_EXAM_ATTEMPTS→QUIZ_QUESTIONS→QUIZZES→MOCK_EXAM_QUESTIONS→MOCK_EXAMS→QUESTIONS, PROGRESS, LEARNING_RECOMMENDATIONS, LESSON_GLOSSARY_TERMS→GLOSSARY_TERMS→LEARNING_RESOURCES→SUMMARIES→LESSONS→UNITS→SUBJECTS, POINTS_TRANSACTIONS, STUDENT_BADGES, STREAKS, AI_INTERACTIONS, COMMUNITY_ANSWERS→COMMUNITY_POSTS, CONTENT_REVIEWS→CONTENT_REVISIONS, AUDIT_LOGS) and restart the API in Development so the seeder re-runs. Better: export `CODEBAC_TEST_CONNECTION` to an isolated DB before running tests so the demo DB is never polluted again. Load-test student: loadtest.student@codebac.org / LoadTest123! (confirmed).

## Remaining code gaps

**None.** `DELETE /api/v1/users/me` was the only remaining handbook endpoint; it is now
done. Account anonymization was explicitly descoped from Sprint 6, then implemented as
the final backend task before pilot deployment.

## Environment facts

- k6 v2.4.0 installed; API runs at `http://localhost:5118` via `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/CodeBac.WebApi` (seeds on startup when SUBJECTS empty)
- Connection string + JWT key live in user-secrets; `.env.local` holds Neon creds (gitignored — rotate that password before pilot)
- Conventions to preserve: points dedup via `UNIQUE(student_id, reason)` + `ON CONFLICT DO NOTHING`; advisory locks `hashtext(...)`; ProblemDetails with `title = ERROR_CODE`; Cairo timezone logic; Arabic-first seed content

## Repo state

- Working dir: `D:\EELU\Graduation Project\CodeBac\CodeBac.Backend` (branch `main`)
- `main` is in sync with `origin/main` after the runner + API tail; working tree clean (only untracked `.zcode/` local config).
- docs/ is gitignored by repo convention — master checklist updates live only on disk.

## Sprint 6 work delivered (committed, verified where noted)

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

## Sandboxed Python runner (BE-08 production path — DONE)

The API refuses in-process execution outside Development (RCE fix), so production needs a
separate runner. It now exists and is wired end-to-end:

- **Service**: `runner/` — FastAPI `POST /run` + `/health`. Runs student code as `nobody`
  with `unshare --net` (no network), `python -I`, `RLIMIT_CPU/AS/FSIZE`, 64 KB output caps,
  1 MB file cap, whole-process-group wall-clock kill, 2-run semaphore, optional
  `X-Internal-Key` auth. `SANDBOX_STRICT=1` fails closed when `unshare` is missing.
- **C# side**: `CodeRunnerClient` sends `X-Internal-Key` when `Runner:InternalKey` is set.
- **Deploy**: `render.yaml` defines `codebac-runner` (frankfurt, `/health`); `DEPLOYMENT.md §5`
  documents secrets and the curl matrix.
- **Tests**: `runner/tests/test_sandbox.py` (pytest: 15 passed, 1 Linux-only skip) and
  `tests/CodeBac.IntegrationTests/RunnerHttpIntegrationTests.cs` — 7 tests that start a real
  uvicorn on port 8199 and drive API → `CodeRunnerClient` → sandbox; skips gracefully when
  Python/uvicorn is unavailable.

## Steps completed (2026-11-17)

1. ✅ Fixed the flaky leaderboard test (leftover int-point champions from earlier runs; now asserts ordering behaviour + int.MaxValue champion) — suite 115/115 at the time.
2. ✅ Full suite green.
3. ✅ Committed in 4 chunks and pushed: f060052 (seeder + tests), 654b3b9 (load/deploy), 3ee21c3 (artifacts + handoff), 2117e31 (remove old sample seeder).
4. ✅ Master checklist updated on disk (docs/ is gitignored — do not try to commit it).
5. ✅ Sandboxed runner service + render blueprint + DEPLOYMENT §5 — commit 7bd4015.
6. ✅ Runner HTTP end-to-end tests committed — fe3a079.
7. ✅ Leaderboard all-time test made idempotent: it left `int.MaxValue` champions behind and
   later runs tied with them, losing the `CreatedAt` tie-break (rank 3 on the third run).
   The test now resets stale `int.MaxValue` profiles first — commit 470edd0. Suite 122/122.
8. ✅ Test DB isolation: `CODEBAC_TEST_CONNECTION` rebinds `CodeBacDbContext` inside
   `ConfigureTestServices` (an env-var-only override lost to `appsettings.Local.json`), and
   `PhaseDGrowthTests` now disposes its service scopes — commit bd57c7b. Documented in README.
9. ✅ Closed three handbook endpoints that had no implementation — `GET /gamification/points`,
   `GET /gamification/badges`, `GET /progress/summary` — with 3 new integration tests and a
   regenerated `artifacts/openapi.json` (50 paths) — commit 2547e7c. Suite 125/125.
10. ✅ Bumped pytest 8.3.4 → 9.0.3 for CVE-2025-71176 / GHSA-6w46-j5rx-g56g (the moderate
    Dependabot alert); runner suite re-verified in a clean venv — commit fc39c88.
11. ✅ Community module (handbook Module 13): posts list/create, answers, best-answer marking
    (post author only, one best per post), `community-write` rate limit, 12 integration tests
    — commit 5f5e8fb. OpenAPI regenerated to 53 paths — commit 10e4e7b. Suite 137/137.
12. ✅ Badge-test hardening: the leaderboard test stopped inserting a duplicate
    "Platinum Master" title each run; the seeder idempotency test now asserts
    `BadgesAdded == 0` + stable IDs instead of a global count — commit b4e1d0c.

## Remaining (all require the user, not code)

1. **Render deploy** (user account): follow DEPLOYMENT.md — deploy the `codebac-api` and `codebac-runner` services from `render.yaml` in region `frankfurt` (co-located with Neon), then set the secrets. The runner is required for exercises in production (local execution refused by design).
2. **Post-deploy load re-run**: run tests/load/*.js against the Render URL (confirmed student JWT needed; see tests/load/README.md), append rows to RESULTS.md.
3. **Pilot/CORS verification** with the Vercel frontend.
4. **Neon password rotation** (the one in .env.local predates everything).
5. **Demo DB hygiene**: integration tests re-pollute Neon with junk subjects. Before the defense demo, wipe domain tables in FK order (keep USERS/roles/REFRESH_TOKENS/BADGES; delete children-first: EXERCISE_SUBMISSIONS→EXERCISE_TEST_CASES→HINTS→EXERCISES, QUIZ_ANSWERS→QUIZ_ATTEMPTS→MOCK_EXAM_ANSWERS→MOCK_EXAM_ATTEMPTS→QUIZ_QUESTIONS→QUIZZES→MOCK_EXAM_QUESTIONS→MOCK_EXAMS→QUESTIONS, PROGRESS, LEARNING_RECOMMENDATIONS, LESSON_GLOSSARY_TERMS→GLOSSARY_TERMS→LEARNING_RESOURCES→SUMMARIES→LESSONS→UNITS→SUBJECTS, POINTS_TRANSACTIONS, STUDENT_BADGES, STREAKS, AI_INTERACTIONS, COMMUNITY_ANSWERS→COMMUNITY_POSTS, CONTENT_REVIEWS→CONTENT_REVISIONS, AUDIT_LOGS) and restart the API in Development so the seeder re-runs. Better: export `CODEBAC_TEST_CONNECTION` to an isolated DB before running tests so the demo DB is never polluted again. Load-test student: loadtest.student@codebac.org / LoadTest123! (confirmed).

## Remaining code gap (optional, needs product decisions)

`DELETE /api/v1/users/me` (account anonymization) is the only handbook endpoint still
unimplemented. It touches submissions/attempts/audit FKs, so it needs an explicit policy
for what is deleted vs. anonymized before implementation.

## Environment facts

- k6 v2.4.0 installed; API runs at `http://localhost:5118` via `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/CodeBac.WebApi` (seeds on startup when SUBJECTS empty)
- Connection string + JWT key live in user-secrets; `.env.local` holds Neon creds (gitignored — rotate that password before pilot)
- Conventions to preserve: points dedup via `UNIQUE(student_id, reason)` + `ON CONFLICT DO NOTHING`; advisory locks `hashtext(...)`; ProblemDetails with `title = ERROR_CODE`; Cairo timezone logic; Arabic-first seed content
