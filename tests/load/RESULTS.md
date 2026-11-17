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

How to reproduce: see [`README.md`](README.md). Record the exact `BASE_URL`
(local vs Render) and whether the service was warm, because Render free cold starts
skew the first percentile.
