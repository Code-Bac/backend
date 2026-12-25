#!/usr/bin/env bash
set -euo pipefail

# Post-deployment smoke test for CodeBac API + sandboxed Python runner (H3).
# Verifies: health, runner health (optional), Vercel CORS preflight, student registration
# (optional), login, curriculum lesson read, and one sandboxed Python code run.
#
# Usage:
#   BASE_URL=https://codebac-api.onrender.com \
#   RUNNER_URL=https://codebac-runner.onrender.com \
#   SMOKE_EMAIL=student@example.com \
#   SMOKE_PASSWORD='YourPassword1!' \
#   ./scripts/smoke-test-deploy.sh
#
# Optional:
#   FRONTEND_ORIGIN=https://codebac.vercel.app  (default)
#   SMOKE_TOKEN=<jwt>                           (skip login if a JWT is already available)
#   SMOKE_TEST_REGISTER=1                       (also verify POST /api/v1/auth/register/student returns 201)

BASE_URL="${BASE_URL:?BASE_URL env var is required (e.g. https://codebac-api.onrender.com)}"
BASE_URL="${BASE_URL%/}"
RUNNER_URL="${RUNNER_URL:-}"
FRONTEND_ORIGIN="${FRONTEND_ORIGIN:-https://codebac.vercel.app}"
SMOKE_EMAIL="${SMOKE_EMAIL:-}"
SMOKE_PASSWORD="${SMOKE_PASSWORD:-}"
SMOKE_TOKEN="${SMOKE_TOKEN:-}"
SMOKE_TEST_REGISTER="${SMOKE_TEST_REGISTER:-0}"

echo "==> 1. API health check: ${BASE_URL}/health"
curl -fsS "${BASE_URL}/health" | python3 -c "import json,sys; d=json.load(sys.stdin); assert d.get('status')=='healthy', d; print('   API healthy:', d.get('service'))"

if [ -n "$RUNNER_URL" ]; then
  RUNNER_URL="${RUNNER_URL%/}"
  echo "==> 1b. Runner health check: ${RUNNER_URL}/health"
  curl -fsS "${RUNNER_URL}/health" | python3 -c "import json,sys; d=json.load(sys.stdin); assert d.get('status')=='healthy', d; print('   Runner healthy')"
fi

echo "==> 2. CORS preflight check for ${FRONTEND_ORIGIN}"
CORS_HEADERS="$(curl -fsS -D - -o /dev/null -X OPTIONS "${BASE_URL}/api/v1/subjects" \
  -H "Origin: ${FRONTEND_ORIGIN}" \
  -H "Access-Control-Request-Method: GET" \
  -H "Access-Control-Request-Headers: authorization" | tr -d '\r')"
echo "$CORS_HEADERS" | grep -iFxq "access-control-allow-origin: ${FRONTEND_ORIGIN}" \
  || { echo "CORS check failed: missing exact Access-Control-Allow-Origin for ${FRONTEND_ORIGIN}" >&2; exit 1; }
echo "$CORS_HEADERS" | grep -iFxq "access-control-allow-credentials: true" \
  || { echo "CORS check failed: missing Access-Control-Allow-Credentials: true" >&2; exit 1; }
echo "   CORS preflight OK"

if [ "$SMOKE_TEST_REGISTER" = "1" ]; then
  echo "==> 3. Registration check: POST /api/v1/auth/register/student"
  RAND_HEX="$(python3 -c 'import secrets; print(secrets.token_hex(8))')"
  REG_EMAIL="smoke_${RAND_HEX}@codebac.test"
  REG_PASS="SmokePass123!"
  REG_BODY_FILE="$(mktemp)"
  REG_STATUS="$(curl -sS -o "$REG_BODY_FILE" -w '%{http_code}' -X POST "${BASE_URL}/api/v1/auth/register/student" \
    -H "Content-Type: application/json" \
    -d "{\"fullName\":\"Deploy Smoke\",\"email\":\"${REG_EMAIL}\",\"password\":\"${REG_PASS}\",\"confirmPassword\":\"${REG_PASS}\"}")"
  if [ "$REG_STATUS" != "201" ]; then
    echo "Registration smoke test expected 201, got ${REG_STATUS}: $(cat "$REG_BODY_FILE")" >&2
    rm -f "$REG_BODY_FILE"
    exit 1
  fi
  rm -f "$REG_BODY_FILE"
  echo "   Registration OK (201 Created for ${REG_EMAIL})"
fi

if [ -z "$SMOKE_TOKEN" ]; then
  if [ -z "$SMOKE_EMAIL" ] || [ -z "$SMOKE_PASSWORD" ]; then
    echo "Set SMOKE_TOKEN or both SMOKE_EMAIL and SMOKE_PASSWORD (confirmed student account)." >&2
    exit 2
  fi
  echo "==> 4. Login: POST /api/v1/auth/login"
  SMOKE_TOKEN="$(SMOKE_EMAIL="$SMOKE_EMAIL" SMOKE_PASSWORD="$SMOKE_PASSWORD" python3 -c 'import json,os; print(json.dumps({"email": os.environ["SMOKE_EMAIL"], "password": os.environ["SMOKE_PASSWORD"]}))' \
    | curl -fsS -X POST "${BASE_URL}/api/v1/auth/login" -H "Content-Type: application/json" -d @- \
    | python3 -c "import json,sys; d=json.load(sys.stdin); tok=d.get('accessToken'); assert tok, d; print(tok)"
  )"
  echo "   Login OK (JWT issued)"
fi

echo "==> 5. Curriculum & lesson read"
SUBJECT_ID="$(curl -fsS "${BASE_URL}/api/v1/subjects" -H "Authorization: Bearer ${SMOKE_TOKEN}" \
  | python3 -c "import json,sys; s=json.load(sys.stdin); assert len(s)>0, s; print(s[0]['id'])")"
LESSON_ID="$(curl -fsS "${BASE_URL}/api/v1/subjects/${SUBJECT_ID}/units" -H "Authorization: Bearer ${SMOKE_TOKEN}" \
  | python3 -c "import json,sys; units=json.load(sys.stdin); lessons=[l for u in units for l in u.get('lessons',[])]; assert len(lessons)>0; print(lessons[0]['id'])")"
curl -fsS "${BASE_URL}/api/v1/lessons/${LESSON_ID}" -H "Authorization: Bearer ${SMOKE_TOKEN}" \
  | python3 -c "import json,sys; l=json.load(sys.stdin); assert l.get('id'), l; print('   Lesson read OK:', l.get('titleEn'))"

echo "==> 6. Sandboxed Python code run: POST /api/v1/code/run"
curl -fsS -X POST "${BASE_URL}/api/v1/code/run" \
  -H "Authorization: Bearer ${SMOKE_TOKEN}" \
  -H "Content-Type: application/json" \
  -d '{"language":"python","code":"print(1 + 1)","stdin":""}' \
  | python3 -c "import json,sys; r=json.load(sys.stdin); assert r.get('success') is True and r.get('stdout','').strip()=='2', r; print('   Code run OK: stdout=2')"

echo "ALL DEPLOYMENT SMOKE CHECKS PASSED."

