# CodeBac Backend — OpenAPI (§15) & Requirements (§26) Traceability Matrix

- **OpenAPI Specification:** [`artifacts/openapi.json`](openapi.json) (89 paths, 93 operations; verified against live `/swagger/v1/swagger.json` by `OpenApiContractTests` and CI drift check)
- **Last synchronized:** 2026-12-25 (`G4 · OpenAPI and traceability sync`)
- **Deferred items:** `DEF-1` (`GET /auth/google` — OAuth outside MVP), `DEF-3` (`FR-COMM-004` — inter-school challenges)

## 1. §15.5 Endpoint Surface Coverage

| Domain | Endpoints (Canonical + Approved Aliases) | Status | Verification |
|---|---|---|---|
| Health | `GET /health`, `GET /api/v1/health` | Done | `OpenApiContractTests` |
| Auth | `POST /auth/register/student`, `POST /auth/register/parent`, `POST /auth/verify-email` (+ `GET /confirm-email`), `POST /auth/resend-verification` (+ `/resend-confirmation`), `POST /auth/login`, `POST /auth/refresh`, `POST /auth/logout`, `POST /auth/forgot-password`, `POST /auth/reset-password`, `POST /auth/change-password` | Done | `AuthContractTests`, `Phase1SecurityAndAuthTests`, `SecurityTests`, `ConcurrencyRaceTests` |
| Users | `GET /users/me`, `GET /users/me/dashboard`, `PUT /users/profile`, `GET /users/me/linking-code`, `POST /users/me/linking-code/regenerate`, `DELETE /users/me` | Done | `RbacTests`, `ParentLinkingTests`, `ReliabilityTests` |
| Curriculum & Lessons | `GET /subjects`, `GET /subjects/{id}/units`, `GET /lessons/{id}`, `PATCH /lessons/{id}/progress`, `GET /lessons/{id}/summary` | Done | `LessonCompletionTests`, `LessonSummaryTests` |
| Glossary | `GET /glossary`, `GET /glossary/{id}` | Done | `GlossaryTests` |
| Exercises & Code | `GET /exercises/{id}`, `POST /exercises/{id}/submit`, `GET /exercises/{id}/submissions`, `GET /exercises/{id}/submissions/{submissionId}`, `GET /exercises/{id}/submissions/{submissionId}/review`, `POST /exercises/{id}/submissions/{submissionId}/review`, `POST /exercises/{id}/hints`, `GET /exercises/{id}/solution`, `POST /code/run`, `GET /code/languages` | Done | `ExerciseStateTests`, `SubmissionHistoryTests`, `CodeReviewTests`, `HintTests`, `ResilienceTests` |
| Quizzes | `GET /quizzes`, `GET /quizzes/{id}`, `POST /quizzes/{id}/attempts` (+ `/start`), `PUT /quizzes/{id}/attempts/{attemptId}/answers`, `POST /quizzes/{id}/attempts/{attemptId}/submit`, `GET /quizzes/{id}/attempts/{attemptId}` | Done | `QuizListTests`, `QuizAnswerSaveTests`, `QuizPolicyTests`, `ConcurrencyRaceTests` |
| Mock Exams | `GET /mock-exams`, `GET /mock-exams/{id}`, `POST /mock-exams/{id}/attempts` (+ `/start`), `POST /mock-exams/{id}/attempts/{attemptId}/submit`, `GET /mock-exams/{id}/attempts/{attemptId}` | Done | `MockExamTests`, `MockExamExpiryTests` |
| Progress & Recommendations | `GET /progress/overview` (+ `/summary`), `GET /progress/weak-topics`, `GET /recommendations` | Done | `ProgressOverviewTests`, `RecommendationTests`, `CoreRulesCoverageTests` |
| AI Tutor | `POST /ai/tutor` (tutor & solver modes), `GET /ai/tutor/history` | Done | `TutorTests`, `TutorHistoryTests`, `SolverTests`, `RateLimitTests` |
| Gamification | `GET /gamification/me`, `GET /gamification/points-history` (+ `/points`), `GET /gamification/badges`, `GET /gamification/leaderboard` | Done | `GamificationMeTests`, `LeaderboardDefaultTests`, `PointsInvariantTests`, `CoreRulesCoverageTests` |
| Community | `GET /community/posts`, `POST /community/posts`, `GET /community/posts/{id}`, `POST /community/posts/{id}/answers`, `PATCH /community/answers/{id}/best`, `DELETE /admin/community/posts/{id}`, `DELETE /community/answers/{id}` | Done | `CommunityTests`, `ReliabilityTests`, `AuditLogTests` |
| Parent | `POST /parent/link`, `GET /parent/students`, `GET /parent/students/{id}/dashboard` (+ `.../progress`) | Done | `ParentLinkingTests`, `ParentDashboardTests`, `RbacTests` |
| Admin & Review | `GET /admin/users`, `PATCH /admin/users/{id}/status`, `POST /admin/users/{id}/{suspend,ban,reactivate,promote-reviewer}`, `POST /admin/reviewers`, `GET/POST /admin/content/{type}`, `PUT/DELETE /admin/content/{type}/{id}`, `POST /admin/content/{type}/{id}/restore`, `POST /admin/revisions/{id}/submit`, `PUT /admin/revisions/{id}`, `GET /admin/audit-log`, `POST /admin/ai/generate-questions`, `GET /review/revisions`, `GET /review/revisions/{id}`, `POST /review/revisions/{id}/{approve,request-changes,reject}` | Done | `AdminSurfaceMatrixTests`, `AdminGovernanceTests`, `AdminContent*Tests`, `ReviewTests`, `AuditLogTests`, `QuestionGenerationTests` |
| Search | `GET /search` | Done | `SearchTests` |

## 2. §26 Functional & Non-Functional Requirements Summary

- **Functional requirements (backend-owned):** All MVP functional requirements (`FR-AUTH-001..006`, `FR-CURR-001..003`, `FR-LESS-001..005`, `FR-GLOS-001..003`, `FR-CODE-003..004`, `FR-EXER-001..006`, `FR-ASMT-001..007`, `FR-PROG-001..002`, `FR-AI-001..006`, `FR-GAME-001..004`, `FR-COMM-001..003`, `FR-PRNT-001..002`, `FR-SRCH-001`) are **Done**; `FR-CURR-004` has its schema columns (`A2a`) ready and read-DTO exposure scheduled in `H2`.
- **Non-functional requirements (backend-owned):** `NFR-PERF-003`, `NFR-RELI-001..002`, `NFR-SECU-001..004`, `NFR-SCAL-001`, `NFR-MAINT-001` are **Done**; `NFR-PERF-002` local co-located baseline is **Done** (`F5`), with expanded multi-role load scripts in `G5` and post-deployment Render verification in `H4`.
- **Error Contract (§15.4):** All error responses (`400`, `401`, `403`, `404`, `409`, `429`, `503`) are declared in `artifacts/openapi.json` as RFC 7807 `application/problem+json` and verified by `OpenApiContractTests.NoUndeclaredStatusCodes`.

