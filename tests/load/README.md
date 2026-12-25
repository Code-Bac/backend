# Load tests (k6)

Three read + transactional scenarios from Execution Plan V2 §6.3 & F5:

| Script | Endpoint mix | P95 target |
|---|---|---|
| `browse.js` | `GET /api/v1/subjects`, `GET /api/v1/subjects/{id}/units`, `GET /api/v1/glossary` | **< 150 ms** |
| `dashboard.js` | `GET /api/v1/users/me/dashboard` | **< 400 ms** |
| `student_flow.js` | `GET /api/v1/search`, `/progress/overview`, `/gamification/me`, `/gamification/points-history`, `/gamification/leaderboard` (`alltime` & `weekly`), `/recommendations`, `/quizzes`, `/ai/tutor/history`, `/community/posts`, `PUT /api/v1/users/profile` (plus optional `PATCH /api/v1/lessons/{id}/progress`) | **< 150 ms** reads / **< 400 ms** aggregates & writes |

Targets are deliberately stricter than the generic `< 1 s` checklist item.

## 1. Get an access token

All endpoints require a student JWT. Use an existing confirmed student account:

```bash
curl -s -X POST "$BASE_URL/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d '{"email":"student@example.com","password":"YourPassword1!"}' \
  | jq -r .accessToken
```

PowerShell:

```powershell
$body = @{ email = 'student@example.com'; password = 'YourPassword1!' } | ConvertTo-Json
$token = (Invoke-RestMethod -Method Post -Uri "$BASE_URL/api/v1/auth/login" `
  -ContentType 'application/json' -Body $body).accessToken
```

Notes:
- Login is rate-limited to 10 requests/minute per IP (`auth-ip` policy).
- The account must have a confirmed email (`RequireConfirmedEmail = true`).

## 2. Pick a subject or lesson id (optional)

`browse.js` discovers the first subject automatically, or you can pin one:

```bash
curl -s "$BASE_URL/api/v1/subjects" -H "Authorization: Bearer $TOKEN" | jq -r '.[0].id'
```

`student_flow.js` always exercises the transactional `PUT /api/v1/users/profile` write
path without extra env vars; pass `-e LESSON_ID=<guid>` only when targeting an
exercise-free lesson for manual `PATCH /api/v1/lessons/{id}/progress`.

## 3. Run

```bash
# Browse mix
k6 run -e BASE_URL="$BASE_URL" -e TOKEN="$TOKEN" -e SUBJECT_ID="$SUBJECT_ID" tests/load/browse.js

# Dashboard mix
k6 run -e BASE_URL="$BASE_URL" -e TOKEN="$TOKEN" tests/load/dashboard.js

# Full Phase C student flow + transactional mix
k6 run -e BASE_URL="$BASE_URL" -e TOKEN="$TOKEN" -e LESSON_ID="$LESSON_ID" tests/load/student_flow.js
```

Install k6 if needed:
- Windows: `winget install k6 --source winget` (or `choco install k6`)
- macOS: `brew install k6`
- Linux: follow https://grafana.com/docs/k6/latest/set-up/install-k6/

## 4. Read the result

k6 prints `http_req_duration` percentiles and exits non-zero when a threshold fails.
Record each run in [`RESULTS.md`](RESULTS.md).

## Environment caveats

- The API talks to Neon over the public internet. Running k6 from a laptop measures
  **laptop → Render → Neon → Render → laptop**; run against the deployed Render URL
  for representative numbers.
- Render free instances spin down after ~15 minutes idle. Warm the service with a
  `GET /health` before starting a run (the first request can take 20–60 s).
- The free tier has very limited CPU; keep `25` VUs as the ramp ceiling unless you
  upgrade. Raise the stages only when you can correlate CPU saturation.
