import http from 'k6/http';
import { check, sleep } from 'k6';

// Curriculum browsing mix: subjects → units → glossary.
// Target (Execution Plan V2 §6.3): P95 < 150 ms for read-only browse endpoints.
//
// Usage:
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e TOKEN=<jwt> -e SUBJECT_ID=<guid> tests/load/browse.js

const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5118').replace(/\/$/, '');
const TOKEN = __ENV.TOKEN;
const SUBJECT_ID = __ENV.SUBJECT_ID;

export const options = {
  scenarios: {
    browse: {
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
    http_req_duration: ['p(95)<150'],
    'http_req_duration{endpoint:subjects}': ['p(95)<150'],
    'http_req_duration{endpoint:units}': ['p(95)<150'],
    'http_req_duration{endpoint:glossary}': ['p(95)<150'],
  },
};

const headers = {
  Authorization: `Bearer ${TOKEN}`,
  Accept: 'application/json',
};

export function setup() {
  if (!TOKEN) throw new Error('TOKEN env var is required (see tests/load/README.md).');

  const res = http.get(`${BASE_URL}/api/v1/subjects`, { headers });
  check(res, { 'setup: subjects 200': (r) => r.status === 200 });

  let subjectId = SUBJECT_ID;
  if (!subjectId && res.status === 200) {
    const body = res.json();
    if (Array.isArray(body) && body.length > 0) subjectId = body[0].id;
  }
  if (!subjectId) throw new Error('SUBJECT_ID env var is required (or seed at least one subject).');
  return { subjectId };
}

export default function (data) {
  const subjects = http.get(`${BASE_URL}/api/v1/subjects`, {
    headers,
    tags: { endpoint: 'subjects' },
  });
  check(subjects, { 'subjects 200': (r) => r.status === 200 });

  const units = http.get(`${BASE_URL}/api/v1/subjects/${data.subjectId}/units`, {
    headers,
    tags: { endpoint: 'units' },
  });
  check(units, { 'units 200': (r) => r.status === 200 });

  const glossary = http.get(`${BASE_URL}/api/v1/glossary?page=1&pageSize=20`, {
    headers,
    tags: { endpoint: 'glossary' },
  });
  check(glossary, { 'glossary 200': (r) => r.status === 200 });

  sleep(1);
}
