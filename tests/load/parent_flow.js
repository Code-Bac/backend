import http from 'k6/http';
import { check, sleep } from 'k6';

// Parent journey mix covering linked student listing, overview dashboard, and progress report:
//   GET /api/v1/parent/students                   (simple read, P95 < 150 ms)
//   GET /api/v1/parent/students/{id}/dashboard    (aggregate read, P95 < 400 ms)
//   GET /api/v1/parent/students/{id}/progress     (aggregate read, P95 < 400 ms)
//
// Usage:
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e PARENT_TOKEN=<jwt> tests/load/parent_flow.js
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e PARENT_TOKEN=<jwt> -e STUDENT_ID=<guid> tests/load/parent_flow.js

const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5118').replace(/\/$/, '');
const TOKEN = __ENV.PARENT_TOKEN || __ENV.TOKEN;
const STUDENT_ID = __ENV.STUDENT_ID;

export const options = {
  scenarios: {
    parent_flow: {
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
    'http_req_duration{endpoint:parent_students}': ['p(95)<150'],
    'http_req_duration{endpoint:parent_dashboard}': ['p(95)<400'],
    'http_req_duration{endpoint:parent_progress}': ['p(95)<400'],
  },
};

const headers = {
  Authorization: `Bearer ${TOKEN}`,
  Accept: 'application/json',
};

export function setup() {
  if (!TOKEN) throw new Error('PARENT_TOKEN (or TOKEN) env var is required (see tests/load/README.md).');

  let studentId = STUDENT_ID;
  if (!studentId) {
    const res = http.get(`${BASE_URL}/api/v1/parent/students`, { headers });
    check(res, { 'setup: parent students 200': (r) => r.status === 200 });
    if (res.status !== 200) {
      throw new Error(`setup: GET /api/v1/parent/students returned HTTP ${res.status} (verify PARENT_TOKEN has role 'parent').`);
    }
    const body = res.json();
    if (Array.isArray(body) && body.length > 0) {
      studentId = body[0].studentId;
    }
  }

  if (!studentId) {
    throw new Error('Parent account has no linked students; link at least one student first (optionally pin with STUDENT_ID).');
  }

  return { studentId };
}

export default function (data) {
  const students = http.get(`${BASE_URL}/api/v1/parent/students`, {
    headers,
    tags: { endpoint: 'parent_students' },
  });
  check(students, { 'parent students 200': (r) => r.status === 200 });

  const dashboard = http.get(`${BASE_URL}/api/v1/parent/students/${data.studentId}/dashboard`, {
    headers,
    tags: { endpoint: 'parent_dashboard' },
  });
  check(dashboard, { 'parent dashboard 200': (r) => r.status === 200 });

  const progress = http.get(`${BASE_URL}/api/v1/parent/students/${data.studentId}/progress`, {
    headers,
    tags: { endpoint: 'parent_progress' },
  });
  check(progress, { 'parent progress 200': (r) => r.status === 200 });

  sleep(1);
}

