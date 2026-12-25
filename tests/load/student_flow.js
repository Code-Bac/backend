import http from 'k6/http';
import { check, sleep } from 'k6';

// Full student flow mix covering Phase C endpoints (C1-C15) and real transactional writes:
// search, progress overview, gamification dashboard, points history, all-time/weekly leaderboards,
// recommendations, quizzes list, tutor history, community posts, and transactional profile updates
// (plus optional exercise-free lesson progress updates when LESSON_ID is supplied).
// Targets (§NFR): simple reads P95 < 150 ms, aggregate/transactional paths P95 < 400 ms.
//
// Usage:
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e TOKEN=<jwt> tests/load/student_flow.js
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e TOKEN=<jwt> -e LESSON_ID=<exercise-free-guid> tests/load/student_flow.js

const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5118').replace(/\/$/, '');
const TOKEN = __ENV.TOKEN;
const LESSON_ID = __ENV.LESSON_ID;

export const options = {
  scenarios: {
    student_flow: {
      executor: 'ramping-vus',
      startVUs: 0,
      stages: [
        { duration: '30s', target: 10 },
        { duration: '1m', target: 25 },
        { duration: '30s', target: 0 },
      ],
      gracefulRampDown: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{endpoint:search}': ['p(95)<150'],
    'http_req_duration{endpoint:recommendations}': ['p(95)<150'],
    'http_req_duration{endpoint:quizzes}': ['p(95)<150'],
    'http_req_duration{endpoint:tutor_history}': ['p(95)<150'],
    'http_req_duration{endpoint:community}': ['p(95)<150'],
    'http_req_duration{endpoint:points_history}': ['p(95)<150'],
    'http_req_duration{endpoint:leaderboard_alltime}': ['p(95)<150'],
    'http_req_duration{endpoint:leaderboard_weekly}': ['p(95)<150'],
    'http_req_duration{endpoint:progress_overview}': ['p(95)<400'],
    'http_req_duration{endpoint:gamification_me}': ['p(95)<400'],
    'http_req_duration{endpoint:profile_update_tx}': ['p(95)<400'],
  },
};

if (LESSON_ID) {
  options.thresholds['http_req_duration{endpoint:lesson_progress_tx}'] = ['p(95)<400'];
}

const headers = {
  Authorization: `Bearer ${TOKEN}`,
  Accept: 'application/json',
  'Content-Type': 'application/json',
};

export function setup() {
  if (!TOKEN) throw new Error('TOKEN env var is required (see tests/load/README.md).');
  return { lessonId: LESSON_ID || null };
}

export default function (data) {
  const search = http.get(`${BASE_URL}/api/v1/search?q=python`, {
    headers,
    tags: { endpoint: 'search' },
  });
  check(search, { 'search 200': (r) => r.status === 200 });

  const overview = http.get(`${BASE_URL}/api/v1/progress/overview`, {
    headers,
    tags: { endpoint: 'progress_overview' },
  });
  check(overview, { 'progress overview 200': (r) => r.status === 200 });

  const gamification = http.get(`${BASE_URL}/api/v1/gamification/me`, {
    headers,
    tags: { endpoint: 'gamification_me' },
  });
  check(gamification, { 'gamification me 200': (r) => r.status === 200 });

  const pointsHistory = http.get(`${BASE_URL}/api/v1/gamification/points-history?page=1&pageSize=20`, {
    headers,
    tags: { endpoint: 'points_history' },
  });
  check(pointsHistory, { 'points history 200': (r) => r.status === 200 });

  const lbAllTime = http.get(`${BASE_URL}/api/v1/gamification/leaderboard?type=alltime`, {
    headers,
    tags: { endpoint: 'leaderboard_alltime' },
  });
  check(lbAllTime, { 'leaderboard alltime 200': (r) => r.status === 200 });

  const lbWeekly = http.get(`${BASE_URL}/api/v1/gamification/leaderboard?type=weekly`, {
    headers,
    tags: { endpoint: 'leaderboard_weekly' },
  });
  check(lbWeekly, { 'leaderboard weekly 200': (r) => r.status === 200 });

  const recs = http.get(`${BASE_URL}/api/v1/recommendations`, {
    headers,
    tags: { endpoint: 'recommendations' },
  });
  check(recs, { 'recommendations 200': (r) => r.status === 200 });

  const quizzes = http.get(`${BASE_URL}/api/v1/quizzes?page=1&pageSize=20`, {
    headers,
    tags: { endpoint: 'quizzes' },
  });
  check(quizzes, { 'quizzes 200': (r) => r.status === 200 });

  const tutorHistory = http.get(`${BASE_URL}/api/v1/ai/tutor/history?page=1&pageSize=20`, {
    headers,
    tags: { endpoint: 'tutor_history' },
  });
  check(tutorHistory, { 'tutor history 200': (r) => r.status === 200 });

  const community = http.get(`${BASE_URL}/api/v1/community/posts?page=1&pageSize=20`, {
    headers,
    tags: { endpoint: 'community' },
  });
  check(community, { 'community 200': (r) => r.status === 200 });

  // Always executes a real committing PostgreSQL UPDATE transaction with pg_advisory_xact_lock
  // by alternating leaderboardOptIn so EF Core emits an actual UPDATE statement.
  const profileTx = http.put(
    `${BASE_URL}/api/v1/users/profile`,
    JSON.stringify({ leaderboardOptIn: ((__VU + __ITER) % 2) === 0 }),
    { headers, tags: { endpoint: 'profile_update_tx' } }
  );
  check(profileTx, { 'profile update tx 204': (r) => r.status === 204 });

  // Optional: only when an explicit exercise-free lesson id is provided.
  if (data.lessonId) {
    const lessonTx = http.patch(
      `${BASE_URL}/api/v1/lessons/${data.lessonId}/progress`,
      JSON.stringify({ status: 'InProgress' }),
      { headers, tags: { endpoint: 'lesson_progress_tx' } }
    );
    check(lessonTx, { 'lesson progress tx 200': (r) => r.status === 200 });
  }

  sleep(1);
}

export function teardown() {
  http.put(
    `${BASE_URL}/api/v1/users/profile`,
    JSON.stringify({ leaderboardOptIn: true }),
    { headers }
  );
}

