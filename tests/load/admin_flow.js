import http from 'k6/http';
import { check, sleep } from 'k6';

// Admin and Reviewer backoffice journey mix covering user directory, audit log,
// unified content management, and optional pending revision queue:
//   GET /api/v1/admin/users?page=1&pageSize=20           (simple read, P95 < 150 ms)
//   GET /api/v1/admin/audit-log?page=1&pageSize=20       (simple read, P95 < 150 ms)
//   GET /api/v1/admin/content/{type}?page=1&pageSize=20  (simple read, P95 < 150 ms)
//   GET /api/v1/review/revisions                         (optional with REVIEWER_TOKEN, P95 < 150 ms)
//
// Usage:
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e ADMIN_TOKEN=<jwt> tests/load/admin_flow.js
//   k6 run -e BASE_URL=https://codebac-api.onrender.com -e ADMIN_TOKEN=<jwt> -e REVIEWER_TOKEN=<jwt> tests/load/admin_flow.js

const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5118').replace(/\/$/, '');
const ADMIN_TOKEN = __ENV.ADMIN_TOKEN || __ENV.TOKEN;
const REVIEWER_TOKEN = __ENV.REVIEWER_TOKEN;
const CONTENT_TYPE = (__ENV.CONTENT_TYPE || '').trim().toLowerCase() || 'lesson';

export const options = {
  scenarios: {
    admin_flow: {
      executor: 'ramping-vus',
      startVUs: 0,
      stages: [
        { duration: '30s', target: 5 },
        { duration: '1m', target: 15 },
        { duration: '30s', target: 0 },
      ],
      gracefulRampDown: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{endpoint:admin_users}': ['p(95)<150'],
    'http_req_duration{endpoint:admin_audit_log}': ['p(95)<150'],
    'http_req_duration{endpoint:admin_content}': ['p(95)<150'],
  },
};

if (REVIEWER_TOKEN) {
  options.thresholds['http_req_duration{endpoint:review_revisions}'] = ['p(95)<150'];
}

const adminHeaders = {
  Authorization: `Bearer ${ADMIN_TOKEN}`,
  Accept: 'application/json',
};

const reviewerHeaders = REVIEWER_TOKEN
  ? {
      Authorization: `Bearer ${REVIEWER_TOKEN}`,
      Accept: 'application/json',
    }
  : null;

export function setup() {
  if (!ADMIN_TOKEN) {
    throw new Error('ADMIN_TOKEN (or TOKEN) env var is required (see tests/load/README.md).');
  }
  return { hasReviewer: Boolean(REVIEWER_TOKEN) };
}

export default function (data) {
  const users = http.get(`${BASE_URL}/api/v1/admin/users?page=1&pageSize=20`, {
    headers: adminHeaders,
    tags: { endpoint: 'admin_users' },
  });
  check(users, { 'admin users 200': (r) => r.status === 200 });

  const auditLog = http.get(`${BASE_URL}/api/v1/admin/audit-log?page=1&pageSize=20`, {
    headers: adminHeaders,
    tags: { endpoint: 'admin_audit_log' },
  });
  check(auditLog, { 'admin audit-log 200': (r) => r.status === 200 });

  const content = http.get(
    `${BASE_URL}/api/v1/admin/content/${encodeURIComponent(CONTENT_TYPE)}?page=1&pageSize=20`,
    {
      headers: adminHeaders,
      tags: { endpoint: 'admin_content' },
    }
  );
  check(content, { 'admin content 200': (r) => r.status === 200 });

  if (data.hasReviewer && reviewerHeaders) {
    const revisions = http.get(`${BASE_URL}/api/v1/review/revisions`, {
      headers: reviewerHeaders,
      tags: { endpoint: 'review_revisions' },
    });
    check(revisions, { 'review revisions 200': (r) => r.status === 200 });
  }

  sleep(1);
}

