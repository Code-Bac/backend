import http from 'k6/http';
import { check, sleep } from 'k6';

// Student dashboard mix: /users/me/dashboard aggregates points, streak, badge,
// curriculum completion and weak topics — the heaviest read path in the API.
// Target (Execution Plan V2 §6.3): P95 < 400 ms.
//
// Usage:
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e TOKEN=<jwt> tests/load/dashboard.js

const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5118').replace(/\/$/, '');
const TOKEN = __ENV.TOKEN;

export const options = {
  scenarios: {
    dashboard: {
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
    http_req_duration: ['p(95)<400'],
  },
};

export function setup() {
  if (!TOKEN) throw new Error('TOKEN env var is required (see tests/load/README.md).');
}

export default function () {
  const res = http.get(`${BASE_URL}/api/v1/users/me/dashboard`, {
    headers: {
      Authorization: `Bearer ${TOKEN}`,
      Accept: 'application/json',
    },
    tags: { endpoint: 'dashboard' },
  });

  check(res, {
    'dashboard 200': (r) => r.status === 200,
    'dashboard has totalPoints': (r) => r.status === 200 && r.json('totalPoints') !== undefined,
  });

  sleep(1);
}
