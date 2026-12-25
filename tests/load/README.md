# Load tests (k6)

Five multi-role read + transactional scenarios covering Student, Parent, and Admin/Reviewer journeys (Execution Plan V2 §6.3, F5, and G5):

| Script | Role | Endpoint mix | P95 target |
|---|---|---|---|
| `browse.js` | Student | `GET /api/v1/subjects`, `GET /api/v1/subjects/{id}/units`, `GET /api/v1/glossary` | **< 150 ms** |
| `dashboard.js` | Student | `GET /api/v1/users/me/dashboard` | **< 400 ms** |
| `student_flow.js` | Student | `GET /api/v1/search`, `/progress/overview`, `/gamification/me`, `/gamification/points-history`, `/gamification/leaderboard` (`alltime` & `weekly`), `/recommendations`, `/quizzes`, `/ai/tutor/history`, `/community/posts`, `PUT /api/v1/users/profile` (plus optional `PATCH /api/v1/lessons/{id}/progress`) | **< 150 ms** reads / **< 400 ms** aggregates & writes |
| `parent_flow.js` | Parent | `GET /api/v1/parent/students`, `GET /api/v1/parent/students/{id}/dashboard`, `GET /api/v1/parent/students/{id}/progress` | **< 150 ms** list / **< 400 ms** aggregates |
| `admin_flow.js` | Admin / Reviewer | `GET /api/v1/admin/users`, `GET /api/v1/admin/audit-log`, `GET /api/v1/admin/content/{type}` (plus optional `GET /api/v1/review/revisions` when `REVIEWER_TOKEN` is set) | **< 150 ms** |

Targets are deliberately stricter than the generic `< 1 s` checklist item.

## 1. Get access tokens

Each scenario requires a confirmed JWT for its corresponding role (`student`, `parent`, `admin`, and optionally `reviewer`):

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

Repeat with parent, admin, and reviewer accounts to populate `PARENT_TOKEN`, `ADMIN_TOKEN`, and `REVIEWER_TOKEN`.

Notes:
- Login is rate-limited to 10 requests/minute per IP (`auth-ip` policy).
- Each account must have a confirmed email (`RequireConfirmedEmail = true`).
- The parent account must be linked to at least one student (`POST /api/v1/parent/link`); `STUDENT_ID` optionally pins which linked student to target instead of auto-discovering the first one.

## 2. Optional target IDs

- `browse.js` auto-discovers the first subject from `GET /api/v1/subjects` (or pass `-e SUBJECT_ID=<guid>`).
- `student_flow.js` always exercises the transactional `PUT /api/v1/users/profile` write path; pass `-e LESSON_ID=<guid>` only when targeting an exercise-free lesson for manual `PATCH /api/v1/lessons/{id}/progress`.
- `parent_flow.js` auto-discovers the first linked student from `GET /api/v1/parent/students` (or pass `-e STUDENT_ID=<guid>`).
- `admin_flow.js` defaults `CONTENT_TYPE=lesson`; pass `-e CONTENT_TYPE=quiz` (or `subject`, `unit`, `exercise`, `question`, `glossary`, `resource`, `summary`, `mock-exam`) to target another content entity, and pass `-e REVIEWER_TOKEN=<jwt>` to also load-test `GET /api/v1/review/revisions`.

## 3. Run k6 scenarios

```bash
# Student browse mix
k6 run -e BASE_URL="$BASE_URL" -e TOKEN="$TOKEN" tests/load/browse.js

# Student dashboard mix
k6 run -e BASE_URL="$BASE_URL" -e TOKEN="$TOKEN" tests/load/dashboard.js

# Full Phase C student flow + transactional mix
k6 run -e BASE_URL="$BASE_URL" -e TOKEN="$TOKEN" -e LESSON_ID="$LESSON_ID" tests/load/student_flow.js

# Parent monitoring journey
k6 run -e BASE_URL="$BASE_URL" -e PARENT_TOKEN="$PARENT_TOKEN" tests/load/parent_flow.js

# Admin + Reviewer backoffice journey
k6 run -e BASE_URL="$BASE_URL" -e ADMIN_TOKEN="$ADMIN_TOKEN" -e REVIEWER_TOKEN="$REVIEWER_TOKEN" tests/load/admin_flow.js
```

Install k6 if needed:
- Windows: `winget install k6 --source winget` (or `choco install k6`)
- macOS: `brew install k6`
- Linux: follow https://grafana.com/docs/k6/latest/set-up/install-k6/

## 4. Reproduce the local co-located baseline (CI & local)

Every CI run executes `LoadProfileTests` against an isolated `postgres:16-alpine` service container and uploads `TestResults/integration-tests.trx` (containing per-endpoint P50/P95 output), `tests/load/RESULTS.md`, and `tests/load/*.js` inside the `ci-artifacts` bundle.

To reproduce the local baseline directly:

```bash
dotnet test tests/CodeBac.IntegrationTests/CodeBac.IntegrationTests.csproj \
  -c Release \
  --filter "FullyQualifiedName~LoadProfileTests" \
  --logger "console;verbosity=detailed"
```

## 5. Read and record the result

k6 prints `http_req_duration` percentiles and exits non-zero when a threshold fails.
Record each run in [`RESULTS.md`](RESULTS.md).

## Environment caveats

- The API talks to Neon over the public internet. Running k6 from a laptop measures
  **laptop → Render → Neon → Render → laptop**; run against the deployed Render URL
  for representative numbers.
- Render free instances spin down after ~15 minutes idle. Warm the service with a
  `GET /health` before starting a run (the first request can take 20–60 s).
- The free tier has very limited CPU; keep `25` VUs (`15` VUs for admin) as the ramp
  ceiling unless you upgrade. Raise the stages only when you can correlate CPU saturation.
