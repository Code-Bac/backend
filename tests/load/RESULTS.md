# Load test results

Targets: browse **P95 < 150 ms**, dashboard **P95 < 400 ms**.

**Environment for the recorded runs:** local API (Development) → **Neon PostgreSQL
eu-central-1 (Frankfurt)**, i.e. every DB round trip pays the Cairo→Frankfurt RTT
(~60–90 ms). The dashboard fires ~7 sequential queries, so its floor is
~7 × RTT ≈ 400+ ms from this topology regardless of app efficiency.

## Results — 2026-11-16 (k6 v2.4.0, 25 VUs, ~2 min per scenario, 0 failed requests)

| Scenario | Requests | Failed | P50 | P95 | Target | Verdict |
|---|---|---|---|---|---|---|
| `browse.js` — GET /subjects | 3115 total | 0 | 83 ms | **114 ms** | < 150 ms | ✅ PASS |
| `browse.js` — GET /glossary | (same run) | 0 | 165 ms | **205 ms** | < 150 ms | ❌ +55 ms |
| `browse.js` — GET /subjects/{id}/units | (same run) | 0 | 249 ms | **337 ms** | < 150 ms | ❌ +187 ms |
| `dashboard.js` — GET /users/me/dashboard (25 VU) | 1045 | 0 | 494 ms | **566 ms** | < 400 ms | ❌ under contention |
| `dashboard.js` — single VU (10 curl samples) | 10 | 0 | 393 ms | **~395 ms** | < 400 ms | ✅ PASS (marginal) |

## Analysis

1. **Network dominates.** `/health` (no DB) responds in ~1 ms locally, so all measured
   latency is DB round trips. `/subjects` (1–2 queries) lands at P95 114 ms — consistent
   with ~60–90 ms per Neon round trip from Cairo.
2. **Dashboard = 7 sequential round trips.** Profile, streak, badge, total lessons,
   completed lessons, weak-topics → ~400 ms single-VU. Under 25 VUs, Npgsql pool wait
   stacks on top → P95 566 ms.
3. **/units is the heaviest browse call** (39 lessons with per-lesson progress subqueries
   + glossary links in one payload).
4. **Expected post-deploy behaviour:** Render `frankfurt` region is co-located with Neon
   (RTT ~2–5 ms). The same request mix drops by ~60 ms × queries/request, which brings
   every endpoint comfortably under target. Re-run these scripts against the deployed
   URL and append rows below.

## Improvement backlog (optional, post-defense)

- Batch dashboard queries into fewer round trips (profile+streak+badge in one query;
  the two lesson counts in one conditional aggregation) → saves 2–3 RTTs.
- `/units`: consider returning lesson progress as one joined query instead of a
  correlated subselect per lesson.

## Re-run rows (post-deploy)

| Date (UTC) | Environment | Scenario | P50 | P95 | Verdict |
|---|---|---|---|---|---|
| _pending_ | Render frankfurt + Neon | browse.js | | | |
| _pending_ | Render frankfurt + Neon | dashboard.js | | | |
| _pending_ | Render frankfurt + Neon | student_flow.js | | | |

## F5 Performance Audit & Latency Baseline — 2026-12-24

### 1. Index Audit (`20261224192654_AddPerformanceIndexes`)

Added 12 composite PostgreSQL indexes covering Phase C–E list, filter, history, community, and leaderboard paths (replacing redundant single-column `IX_AUDIT_LOGS_user_id` and `IX_COMMUNITY_POSTS_lesson_id`, and making `AdminController.GetAuditLog`'s `?action=` filter sargable):

- `CONTENT_REVISIONS`: `IX_CONTENT_REVISIONS_status_created_at (status, created_at)`, `IX_CONTENT_REVISIONS_type_entity_rev (content_type, content_id, revision_number)`
- `AUDIT_LOGS`: `IX_AUDIT_LOGS_created_at (created_at, log_id)`, `IX_AUDIT_LOGS_action_created_at (action, created_at)`, `IX_AUDIT_LOGS_user_created_at (user_id, created_at)`
- `LEARNING_RECOMMENDATIONS`: `IX_LEARNING_RECOMMENDATIONS_student_created (student_id, created_at)`
- `POINTS_TRANSACTIONS`: `IX_POINTS_TRANSACTIONS_student_created (student_id, created_at)`, `IX_POINTS_TRANSACTIONS_created_student (created_at, student_id)`
- `STUDENT_PROFILES`: `IX_STUDENT_PROFILES_leaderboard (leaderboard_opt_in, total_points)`
- `AI_INTERACTIONS`: `IX_AI_INTERACTIONS_student_lesson_created (student_id, lesson_id, created_at)`
- `COMMUNITY_POSTS`: `IX_COMMUNITY_POSTS_created_at (created_at, post_id)`, `IX_COMMUNITY_POSTS_lesson_created (lesson_id, created_at, post_id)`

### 2. Expanded k6 Profile (`student_flow.js`)

Added [`student_flow.js`](student_flow.js) ramping up to 25 VUs across the new Phase C endpoints (`/search`, `/progress/overview`, `/gamification/me`, `/gamification/points-history`, `/gamification/leaderboard` for both `alltime` and `weekly`, `/recommendations`, `/quizzes`, `/ai/tutor/history`, `/community/posts`) plus a real committing transactional write (`PUT /api/v1/users/profile` alternating `leaderboardOptIn` with `pg_advisory_xact_lock` so EF Core emits an actual SQL `UPDATE`, with `teardown()` restoring `true`, plus optional `PATCH /api/v1/lessons/{id}/progress` with a conditional `p(95)<400` threshold when an exercise-free `LESSON_ID` is supplied), asserting `p(95)<150` for simple reads and `p(95)<400` for aggregate/transactional paths. Also scoped `[EnableRateLimiting("ai")]` to `POST /api/v1/ai/tutor` only so DB-only `GET /api/v1/ai/tutor/history` reads do not consume LLM rate-limit permits.

### 3. Local Co-Located Baseline (`LoadProfileTests`, Release build → local Docker `postgres:16-alpine`)

Topology: in-process ASP.NET Core `TestWebApplicationFactory` (Release) against an isolated local `postgres:16-alpine` container (sub-millisecond loopback RTT, approximating co-located Render Frankfurt + Neon Frankfurt). Every measured read, aggregate, and transactional path is warmed up prior to sampling; 20 samples per read/aggregate endpoint, 10 samples each for `PUT /users/profile` (alternating `leaderboardOptIn` so every iteration emits a real SQL `UPDATE`) and `PATCH /lessons/{id}/progress`, and 5 samples each for the 3 quiz transactional endpoints (`start`, `save`, `submit`). Note: `LoadProfileTests` runs against the seeded curriculum plus 1 seeded row per new table (measuring EF/SQL overhead and verifying index presence rather than large-table selectivity); run `tests/load/student_flow.js` with k6 against the deployed Render + Neon environment to capture multi-VU production percentiles.

| Path | Category | P50 | P95 | Target | Verdict |
|---|---|---|---|---|---|
| `GET /api/v1/subjects` | Simple Read | 4.9 ms | **6.7 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/subjects/{id}/units` | Simple Read | 5.8 ms | **6.9 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/glossary` | Simple Read | 4.7 ms | **5.4 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/search?q=Python` | Simple Read | 11.7 ms | **31.1 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/recommendations` | Simple Read | 6.2 ms | **7.0 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/quizzes` | Simple Read | 25.0 ms | **37.6 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/gamification/points-history` | Simple Read | 5.1 ms | **7.6 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/gamification/leaderboard?type=alltime` | Simple Read | 4.2 ms | **4.7 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/gamification/leaderboard?type=weekly` | Simple Read | 4.7 ms | **5.8 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/community/posts` | Simple Read | 5.8 ms | **7.6 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/ai/tutor/history` | Simple Read | 5.4 ms | **5.9 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/admin/audit-log?action=f5_perf_seed` | Simple Read | 5.6 ms | **6.3 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/review/revisions` | Simple Read | 3.1 ms | **4.3 ms** | < 150 ms | ✅ PASS |
| `GET /api/v1/users/me/dashboard` | Aggregate Read | 19.2 ms | **21.5 ms** | < 400 ms | ✅ PASS |
| `GET /api/v1/progress/overview` | Aggregate Read | 13.9 ms | **16.2 ms** | < 400 ms | ✅ PASS |
| `GET /api/v1/gamification/me` | Aggregate Read | 17.1 ms | **19.1 ms** | < 400 ms | ✅ PASS |
| `PUT /api/v1/users/profile` (real `UPDATE`) | Transactional Write | 16.0 ms | **78.8 ms** | < 400 ms | ✅ PASS |
| `PATCH /api/v1/lessons/{id}/progress` | Transactional Write | 17.6 ms | **32.5 ms** | < 400 ms | ✅ PASS |
| `POST /api/v1/quizzes/{id}/attempts` | Transactional Write | 24.2 ms | **38.4 ms** | < 400 ms | ✅ PASS |
| `PUT /api/v1/quizzes/{id}/attempts/{attemptId}/answers` | Transactional Write | 19.4 ms | **24.6 ms** | < 400 ms | ✅ PASS |
| `POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit` | Transactional Write | 42.8 ms | **66.5 ms** | < 400 ms | ✅ PASS |

How to reproduce: see [`README.md`](README.md). Record the exact `BASE_URL`
(local vs Render) and whether the service was warm, because Render free cold starts
skew the first percentile.
