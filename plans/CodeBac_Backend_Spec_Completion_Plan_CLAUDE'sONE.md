# CodeBac — Main Backend Completion Plan (Spec V4)

> **Source of truth:** `CodeBac_Project_Specification_V4_Final.md` (CB-SPEC-V4.0)
> **Target repo:** `D:\EELU\Graduation Project\CodeBac\CodeBac.Backend`
> **Baseline commit:** `dd7ad1f` (main) plus the uncommitted quiz-attempt/assessment edits
> **Goal:** close every backend-owned requirement in the spec (FR, NFR, §14 schema, §15 API catalog, §9 business rules, §24 testing)
> **Execution rule:** tasks are listed in dependency order. Phase letters are traceability labels, not execution blocks. A task appears outside its phase block when another task depends on it.

---

## 1. Objective and success definition

Raise the Main Backend from **~73% of full V4** (≈90% of Phase-1 MVP) to **100% of the backend-owned requirements**, then hold it there with contract and regression tests.

Full V4 is complete when:

1. Every endpoint in §15.5 exists with the specified method, role, request/response shape and status codes, or a documented, approved alias.
2. Every §9 business rule is enforced server-side and covered by a test.
3. The §14 schema is fully represented (columns, constraints, soft delete) in EF Core migrations.
4. Every FR whose owner is the backend passes its acceptance criteria; frontend-only FRs have a working contract.
5. The §24.2 Definition of Done is satisfiable: tests green in CI, OpenAPI regenerated, security scan clean, load targets met.

---

## 2. Current baseline (evidence)

| Area | Coverage | Notes |
|---|---:|---|
| Overall V4 backend | **73%** | weighted against 54 FR + 15 NFR + 72 catalog endpoints |
| Phase-1 MVP backend | **88–90%** | core learning journey works end-to-end |
| Build | green | `dotnet build src/CodeBac.WebApi/CodeBac.WebApi.csproj` → 0 warnings / 0 errors |
| Tests | 129 `[Fact]`/`[Theory]` methods | integration-heavy; few unit tests |
| API surface | 53 OpenAPI paths | spec catalog ≈ 72 rows |

**Strong:** auth lifecycle, refresh rotation, exercise engine (lease/heartbeat idempotency, hidden tests, 5 attempts, 20 pts once), polls/quizzes, mock exams, weak topics, gamification, parent read-only portal, community, anonymization, 37-table schema, seeded S1 curriculum (13 units / 39 lessons / 585 questions), sandboxed Python runner.

**Weak:** admin content-governance pipeline (biggest), exercise `Attempted` state and lesson gating, several read endpoints, recommendations, AI contract depth, schema drift, auth error contract, service-layer separation, CI, resilience handlers.

**Working-tree caution:** the tree is dirty (modified quiz DTOs/options/entity/config, `QuizzesController.cs`, `appsettings.json`, plus an untracked `RemoveMasteryTierFromQuizAttempts` migration). A1 reconciles this before any new migration.

---

## 3. Scope and execution rules

**In scope (this repo):** `src/CodeBac.Domain`, `src/CodeBac.Application`, `src/CodeBac.Infrastructure`, `src/CodeBac.WebApi`, `tests/*`, `runner/` (contract only), OpenAPI and schema artifacts.

**Out of scope (owned elsewhere):**

- React frontend rendering and UX (FR-CODE-001, FR-LESS-001 rendering, NFR-USAB, NFR-ACCS, NFR-PERF-001).
- FastAPI AI Service implementation (`C:\...\CodeBac\codebac-ai`) — currently provides the RAG Tutor (`POST /tutor/ask` and `GET /lessons`). Personalization/weak topics and any future recommendations are owned by the Main Backend via deterministic calculations (`WeakTopicService`), with no AI recommendations model.
- Ministry content authoring for Secondary 2.
- Deferred engine choices (§11.6).

**Execution rules:**

1. **One task = one reviewable PR.** If a task grows beyond one PR, split it before starting.
2. **Tests ship in the same PR** as the code they cover. There is no separate test phase.
3. **No task starts before its dependencies are merged.**
4. **One migration per logical change.** Never edit an applied migration; add a new one.
5. **The execution order in §5 is the order to work in.** It is a topological order of the task dependencies.
6. **Deferred work is not in the execution order.** It is recorded separately in §12.

---

## 4. Ratified decisions and spec conflicts

These decisions are fixed. Each is written so implementation is not blocked.

### 4.1 Ratified decisions

| # | Decision | Implementation consequence |
|---|---|---|
| **R1** | **Leaderboard:** students participate **by default** (FR-AUTH-004) and may **opt out**. | `leaderboard_opt_in` defaults to `true`; leaderboards exclude only explicit opt-outs; profile update can toggle it; tests cover default-on and opt-out. **§9.8 is a spec conflict** and must be corrected in the spec text. |
| **R2** | **Quiz points:** policy-based (`Highest`/`Latest`), **5 points per correct answer**, awarded **once only**. | The counted attempt is recomputed on each submit; only correct questions in the counted attempt are award-eligible; per-question ledger keys (`quizq:{quizId}:{questionId}`) make awards idempotent. Retry and concurrent-submission tests are mandatory. |
| **R3** | **Hints:** AI-generated with **authored fallback**, **maximum 2 progressive hints**. | Dedicated `STUDENT_HINT_CONSUMPTIONS` table (not `AI_INTERACTIONS` string matching); AI `/internal/hint` primary; authored `HINTS` row fallback; third request → `409 HINT_LIMIT_REACHED`; quota enforced by a partial unique index so concurrency cannot exceed 2. |
| **R4** | **Defer** Google OAuth and **all Secondary 2 content**. MVP is **Secondary 1 only**. | `GET /auth/google` remains absent; `AuthResponseDto` stays extensible. No S2 seed, tests, or migration. Inter-school challenges remain deferred. |
| **R5** | **New-content revisions:** nullable `content_id` plus JSON snapshots. | `ContentRevision.EntityId` becomes `Guid?`; `content_id` becomes nullable; approval creates the entity when `NULL` and updates when populated. **No pre-generated IDs.** See §4.2. |
| **R6** | **Tests live inside each task.** | Every task below lists its own tests. Phase G closes only CI, concurrency, and coverage gaps. |
| **R7** | **The AI service contract is fixed in Phase A with a mock; personalization/recommendations stay backend-only.** | Typed DTOs, `IAiService` methods, and a fake HTTP server in A9 (noting `codebac-ai` currently exposes RAG Tutor `POST /tutor/ask` and `GET /lessons`). There is **no** AI recommendations model: `WeakTopicService` and any future recommendations (`D1`) run purely on deterministic backend calculations. |

### 4.2 R5 finding — `NULL` replaces `Guid.Empty`

**`NULL` is the correct design and it solves new-content creation without pre-generated IDs.**

Evidence:

1. Spec §14 defines `CONTENT_REVISIONS.content_id` as **nullable, no foreign key**. It also defines `content_type`, `revision_number`, `content_data`, `status`, `created_by`, `created_at`.
2. Current code stores `entity_id uuid NOT NULL`; `AdminController` writes `Guid.Empty` as a sentinel for a new question.
3. The column is **not a foreign key** and has **no unique index**, so PostgreSQL has no reason to reject `NULL`. The only blockers are the non-nullable `Guid` CLR property and the EF configuration.
4. Therefore:
   - `ContentRevision.EntityId` → `Guid?`.
   - `GovernanceConfiguration` maps `content_id` as nullable.
   - New drafts persist with `EntityId = null`, not `Guid.Empty`.
   - On approval, if `EntityId is null`, the type registry creates the entity, generates its ID, assigns it back to `revision.EntityId`, applies the snapshot, and writes the review and audit rows in one transaction.
   - If `EntityId` is populated, approval updates the existing entity.
5. Pre-generated IDs are **not required** and add coordination cost. Keep them only as a fallback if a future integration needs the ID before approval.
6. Migration: alter `content_id` to nullable, backfill existing `Guid.Empty` rows to `NULL`, add `revision_number` if missing.

Acceptance for this finding: a draft revision with `content_id = NULL` can be created, listed, submitted, and approved; approval creates exactly one row in the target table; a second approval returns `REVISION_NOT_PENDING`.

### 4.3 Spec conflicts to record and fix

| # | Conflict | Resolution in this plan | Action |
|---|---|---|---|
| **C1** | **Leaderboard default:** FR-AUTH-004 says default `true`; §9.8 says opt-in / default not participating. | Follow **FR-AUTH-004**: participate by default, opt out. | Correct §9.8 text; add a one-line note to the spec change log. |
| **C2** | **Lesson completion:** §9.1/§9.3 say an exercise counts as finished when **Solved or Attempted**; decision record Q1 previously said **all Solved**. | **Resolved:** follow **§9.1**. `Attempted` counts for unlocking the next lesson; points are awarded only for `Solved`. Lesson bonus (10) only when every exercise is `Solved`; exercise points (20) only on a correct solve. | Decision record Q1 updated. See B2. |
| **C3** | **Parent linking code expiry:** §9.9 says the code **does not expire**; decision record Q5 previously proposed an expiry window. | **Resolved:** **no expiry**. Keep `expires_at` nullable so a future window can be enabled without a migration. | Decision record Q5 updated. See B7. |
| **C4** | **Content revision schema:** §14 uses `content_type` / `content_data` / `revision_number` / `created_by` / nullable `content_id`; current code uses `entity_type` / `content_snapshot` / `author_id` / non-nullable `entity_id`. | Align columns and CLR mapping in A2c and A8. | Migration `AlignResourceAndRevisionColumns` (A2c). |
| **C5** | **Quiz point award scope:** §9.5 says points follow the counted attempt; current code awards per-question across attempts. | R2: count only the counted attempt's correct questions; insert-only per-question ledger rows; no clawback. | Document the "once per question, monotonic, no clawback" rule in the ADR; tests in B3. |
| **C6** | **Hint provenance:** §15 says hints call the AI service; §9.4 describes authored progressive hints. | R3 hybrid: AI primary, authored fallback, maximum 2. | Document in the hint ADR; tests in B5. |
| **C7** | **Google OAuth** is optional and outside the MVP. | Defer. | Keep `AuthResponseDto` extensible; no endpoint. See `DEF-1`. |
| **C8** | **Secondary 2 content** is Phase 2 and does not exist in the seed. | Defer; MVP is S1 only. | Content-team task outside this plan. See `DEF-2`. |

---

## 5. Execution order

The table is the canonical order. Task cards in §6 appear in the same order.

| # | ID | Task | Depends on |
|---:|---|---|---|
| 1 | A1 | Consolidate migration history | — |
| 2 | G1 | CI workflow | A1 |
| 3 | H5 | Demo database hygiene | A1 |
| 4 | A2a | Spec columns and indexes | A1 |
| 5 | A2b | Soft delete | A2a |
| 6 | A2c | Resource and revision column alignment | A2b |
| 7 | A3 | RFC 7807 error contract | A1 |
| 8 | A4 | Auth contract and missing flows | A3 |
| 9 | A5 | Profile access for all roles and leaderboard preference | A3, A4 |
| 10 | A6 | API conventions pass | A3 |
| 11 | A7 | Idempotency keys for write paths | A1, A3 |
| 12 | A8 | Content revision identity: nullable `content_id` | A2c |
| 13 | A9 | AI service contract and mock (RAG Tutor & proxies) | A3 |
| 14 | B1 | Exercise terminal states and `Attempted` | A2c, A3 |
| 15 | B2 | Lesson completion per §9.1 | B1, A7 |
| 16 | B3 | Quiz score policy and points | A2c, A7 |
| 17 | B4 | AI review trigger only on correct submission | B1, A9 |
| 18 | B5 | Progressive hints: AI, authored fallback, maximum 2 | B1, A9 |
| 19 | B6 | Attempt expiry consistency | B3 |
| 20 | B7 | Parent linking rules | A2c, A3 |
| 21 | B8 | Leaderboard default: participate, opt out | A5 |
| 22 | B9 | Points invariants audit | B2, B3 |
| 23 | C1 | Submission history | B1, A6 |
| 24 | C2 | Submission review state | C1, B4 |
| 25 | C3 | Lesson summary | A2c, B2 |
| 26 | C4 | Glossary detail and search | A2c, A6 |
| 27 | C5 | Quiz list and quota | B3, A6 |
| 28 | C6 | Save quiz answers | B3, B6, A7 |
| 29 | C7 | Mock exam detail | A2c |
| 30 | D1 | Recommendation pipeline (backend calculations only) | B3 |
| 31 | D2 | Tutor contract depth | A9 |
| 32 | C8 | Tutor history | D2, A6 |
| 33 | C9 | Recommendations endpoint | D1, A6 |
| 34 | C10 | Gamification dashboard | B8, A6 |
| 35 | C11 | Community post detail | A2c, A6 |
| 36 | C12 | Community answer moderation | A2c, A3 |
| 37 | C13 | Unified search | A2c, A6 |
| 38 | C14 | Progress overview | B2, A6 |
| 39 | C15 | Parent dashboard alias | C14, B7 |
| 40 | E1 | Content type registry and lesson descriptor | A2c, A8 |
| 41 | E2 | Descriptors: subjects, units, glossary | E1 |
| 42 | E3 | Descriptors: resources, summaries, questions | E1 |
| 43 | E4 | Descriptors: exercises, quizzes, mock exams | E1 |
| 44 | E5 | Admin content read | E1, A6 |
| 45 | E6 | Admin content create | E1, E5, A8 |
| 46 | E7 | Admin content update | E6 |
| 47 | E8 | Admin content soft delete | E7, A2c |
| 48 | E9 | Admin content restore | E8 |
| 49 | E10 | Revision numbering and submit | E6, E7, A8 |
| 50 | E11a | Approval for all content types | E10, E2, E3, E4 |
| 51 | E11b | Revision diff | E11a |
| 52 | E11c | Re-index marker | E11a |
| 53 | E12 | Request-changes and resubmit | E11a |
| 54 | E13 | Audit log read | E8, E9, E10, E11a, E12 |
| 55 | E14 | Reviewer administration | A4, A5 |
| 56 | E15 | Admin transactionality and concurrency | E11a, E12 |
| 57 | E16 | Admin surface regression matrix | E1–E15 |
| 58 | D4 | AI code review retrieval | C2, B4, A9 |
| 59 | D5 | AI question generator hardening | E11a, A8, A9 |
| 60 | D6 | Step-by-step solver | D2 |
| 61 | F1 | HTTP resilience for AI and runner | A3, A9 |
| 62 | F2 | Rate limiting | A3 |
| 63 | F3 | Security hardening | A4, A7 |
| 64 | F4 | Reliability | B2, B3, E15 |
| 65 | F5 | Performance | C1–C15, F1 |
| 66 | F6 | Observability | A6, F1 |
| 67 | G2 | Concurrency suite | B2, B3, B5, A7, E15 |
| 68 | G3 | Coverage-gap closure | A1–E16 |
| 69 | G4 | OpenAPI and traceability sync | C1–C15, E16 |
| 70 | G5 | Load profile and evidence | F5 |
| 71 | H2 | Textbook references support | A2a |
| 72 | H3 | Render deployment | F1, F3, G1 |
| 73 | H6 | Schema artifact | A1–E16 |
| 74 | H4 | Post-deployment load and pilot verification | H3, G5 |

**Why the order looks the way it does:**

- G1 and H5 come right after A1 so every later PR runs in CI against an isolated database.
- A1–A9 establish the schema, error contract, auth contract, conventions, idempotency, nullable revision identity, and the fixed AI contract (without any AI recommendations model).
- B1–B9 enforce the §9 business rules and points invariants before any endpoint exposes them.
- C1–C7 add the student-facing reads and quiz-answer writes that do not depend on the recommendation or extended AI tutor contracts.
- D1 and D2 are placed before C8 and C9 because those endpoints expose backend-calculated recommendation and tutor-history data.
- C8–C15 complete the student and parent read surface.
- E1–E16 complete the admin governance and review pipeline. The whole block precedes D5 because generated questions may only become pending revisions and may only be published by the approval pipeline.
- D4–D6 close the remaining AI features against the completed endpoints and pipeline.
- F1–F6, G1–G5, and H2–H6 harden, verify, and deploy the finished surface. H4 is last because it requires both deployment and the load profile.

---

## 6. Task cards

Each card is one reviewable PR. The card order matches §5.

### Phase A — Foundation and contracts

#### A1 · Consolidate migration history

**Status:** [x] Done

**What to do:** First commit the uncommitted work on a branch. Back up every existing database and record the rows in `__EFMigrationsHistory` for each. Never delete, rename, or rewrite a migration that any of them has applied. Write down how to restore the backup. Then pick one canonical migrations folder, move the untracked quiz migration into it, remove duplicate snapshots/designers, confirm the migrations assembly in `Program.cs`, and verify the history with `dotnet ef migrations list` and `dotnet ef migrations has-pending-model-changes`.

**Files to change:** `src/CodeBac.Infrastructure/Migrations/`, `src/CodeBac.Infrastructure/Persistence/Migrations/`, `src/CodeBac.Infrastructure/Migrations/CodeBacDbContextModelSnapshot.cs`, `src/CodeBac.WebApi/Program.cs`.

**Dependencies:** None.

**Acceptance criteria:** One linear migration history and one model snapshot; `dotnet ef database update` succeeds on a clean PostgreSQL database; no pending model changes after the build; the existing test suite still passes; a copy of each existing database upgrades without data loss; the restore procedure has been tried once.

**Tests:** `MigrationHistoryTests.SingleSnapshotExists`; `MigrationHistoryTests.CleanDatabase_AppliesAllMigrations` (opt-in via `CODEBAC_TEST_CONNECTION`); `MigrationHistoryTests.NoPendingModelChanges`; a manual upgrade and restore run on a database copy.

---

#### G1 · CI workflow

**Status:** [x] Done

**What to do:** Add `.github/workflows/ci.yml` with restore, build, unit tests, integration tests against a PostgreSQL service (`CODEBAC_TEST_CONNECTION`), an OpenAPI drift check, and artifact upload.

**Files to change:** new `.github/workflows/ci.yml`; `tests/CodeBac.IntegrationTests/TestConfiguration.cs` if the connection variable needs adjustment.

**Dependencies:** A1.

**Acceptance criteria:** CI is green on a clean clone; all suites run; the OpenAPI drift check fails on an uncommitted contract change.

**Tests:** The existing suites run in CI; the workflow itself is the test.

---

#### H5 · Demo database hygiene

**Status:** [~] Code, tests, and reset docs done — pending manual Neon password rotation

**What to do:** Isolate the demo database from the test database, rotate the Neon password, and document the seed/reset procedure.

**Files to change:** `.env.local` template; `README.md`; `tests/CodeBac.IntegrationTests/TestConfiguration.cs`; deployment notes.

**Dependencies:** A1.

**Acceptance criteria:** Tests never touch the demo database; the password is rotated; the reset procedure reproduces the seed.

**Tests:** `DemoDatabaseTests.ConnectionIsIsolated`; smoke test after reset.

---

#### A2a · Spec columns and indexes

**Status:** [x] Done

**What to do:** Add the missing columns and indexes required by §14.4 and the student read paths.

- `LESSONS`: add `textbook_reference`, `estimated_duration` (FR-CURR-004).
- `EXERCISES`: add `difficulty`.
- `QUESTIONS`: add `textbook_reference`.
- Add indexes: `lessons(unit_id, order_index)`, `exercises(lesson_id)`, `questions(lesson_id)`.

**Files to change:** `Lesson.cs`, `Exercise.cs`, `Question.cs`, `CurriculumConfiguration.cs`, `CurriculumSeeder.cs`, the lesson and exercise DTOs, new migration `*_AddSpecColumns.cs`.

**Dependencies:** A1.

**Acceptance criteria:** Generated SQL matches the §14 columns; the seed still creates 13 units / 39 lessons / 585 questions with the new columns populated or explicitly defaulted.

**Tests:** `SchemaTests.SpecColumnsExist`; `CurriculumSeederTests.Seed_StillPasses_AfterAlignment`; round-trip tests for `textbook_reference`, `estimated_duration`, and `difficulty`.

---

#### A2b · Soft delete

**Status:** [x] Done

**What to do:** Add `deleted_at` and `deleted_by` to soft-deletable tables. Enforce with global query filters or explicit `!IsDeleted` filters; admin restore must still see deleted rows.

**Files to change:** `BaseEntity.cs`, `ISoftDeletable.cs`, entity configurations, new migration `*_AddSoftDelete.cs`.

**Dependencies:** A2a.

**Acceptance criteria:** No student-visible query returns soft-deleted rows; admin queries can see them.

**Tests:** `SoftDeleteTests.StudentQueriesExcludeDeletedRows`; `SoftDeleteTests.AdminCanSeeDeletedRows`.

---

#### A2c · Resource and revision column alignment

**Status:** [x] Done

**What to do:** - `LEARNING_RESOURCES`: rename `caption` to `title`.
- `CONTENT_REVISIONS`: map `EntityType` to `content_type`, `ContentSnapshot` to `content_data`, `AuthorId` to `created_by`; add `revision_number`; leave `content_id` for A8.
- Use column renames, not drop and add, so existing data is kept.

**Files to change:** `LearningResource.cs`, `ContentRevision.cs`, `ContentReview.cs`, `GovernanceConfiguration.cs`, `LearningResourceDto.cs`, `RevisionDtos.cs`, new migration `*_AlignResourceAndRevisionColumns.cs`.

**Dependencies:** A2b.

**Acceptance criteria:** Columns match §14; existing rows keep their values; no build warnings.

**Tests:** `SchemaTests.RenamedColumnsExist`; `MigrationTests.Rename_PreservesData`.

---

#### A3 · RFC 7807 error contract

**Status:** [x] Done

**What to do:** Replace every ad-hoc error body with the §15.4 Problem Details envelope: `type`, `title`, `status`, `code`, `detail`, `errors`, `correlationId`, content type `application/problem+json`.

- Map `AppException`, not-found, forbidden, conflict, Identity failures, model-validation errors, rate limiting, and unhandled exceptions.
- Normalise `[ApiController]` `ValidationProblemDetails` into the same envelope.
- Add every §15.4 error code to `ErrorCodes` (`EMAIL_NOT_VERIFIED`, `ACCOUNT_SUSPENDED`, `ACCOUNT_LOCKED`, `HINT_LIMIT_REACHED`, `ATTEMPT_EXPIRED`, `REVISION_NOT_PENDING`, `RUNNER_UNAVAILABLE`, `AI_UNAVAILABLE`, and the rest).
- Never leak stack traces or internal exception messages in production.

**Files to change:** `src/CodeBac.WebApi/Middleware/ExceptionHandlingMiddleware.cs`; `src/CodeBac.Application/Common/AppException.cs` plus `NotFoundException`, `ForbiddenException`, `ConflictException`, `ServiceUnavailableException`; new `src/CodeBac.Application/Common/ErrorCodes.cs`; `src/CodeBac.WebApi/Program.cs`; every controller with a custom `BadRequest(new { error = ... })` or anonymous error body.

**Dependencies:** A1.

**Acceptance criteria:** 400/401/403/404/409/422/429/500/503 all return the same envelope shape; validation errors populate `errors` as `field → string[]`; `correlationId` is always present and matches the response header; no controller returns an anonymous `{ error = ... }` body.

**Tests:** `ProblemDetailsContractTests` parameterised over status codes; `ValidationProblemTests.ModelState_IsNormalised`; `CorrelationTests.ErrorResponse_ContainsCorrelationId`.

---

#### A4 · Auth contract and missing flows

**Status:** [x] Done

**What to do:** Complete the auth surface and error semantics required by FR-AUTH-001/002/004/006.

- Add `POST /auth/change-password` (authenticated, current password required, revoke other refresh tokens).
- Add `POST /auth/verify-email` and `POST /auth/resend-verification`; keep the existing GET and `resend-confirmation` routes as aliases.
- Add `ConfirmPassword` to both register DTOs; return `400 VALIDATION_ERROR` on mismatch.
- Return `403 EMAIL_NOT_VERIFIED`, `403 ACCOUNT_SUSPENDED`, `429 ACCOUNT_LOCKED` instead of a generic 401.
- Align the login response: `{ accessToken, expiresIn, user { id, fullName, role }, streak { current, longest } }`.
- Stop collecting `Gender` at registration (NFR-SECU-003); allow it only through profile update.
- Detect refresh-token reuse and revoke the whole token family when a rotated token is reused.

**Files to change:** `src/CodeBac.WebApi/Controllers/AuthController.cs`; `src/CodeBac.Application/DTOs/Auth/StudentRegisterDto.cs`, `ParentRegisterDto.cs`, `LoginDto.cs`, new `ChangePasswordDto.cs`, `AuthResponseDto.cs`; `src/CodeBac.Infrastructure/Services/EmailSender.cs` (only if aliases need it); Identity/JWT configuration in `src/CodeBac.WebApi/Extensions/ServiceCollectionExtensions.cs`.

**Dependencies:** A3.

**Acceptance criteria:** FR-AUTH-001/002/004/006 acceptance criteria pass; a suspended or unverified account gets the specified code, not 401; change-password revokes every other refresh token and keeps the current session active; registration never stores gender.

**Tests:** `AuthFlowTests.Register_Confirm_Login_Refresh_Logout`; `.UnverifiedEmail_Returns403_EMAIL_NOT_VERIFIED`; `.SuspendedAccount_Returns403_ACCOUNT_SUSPENDED`; `.Lockout_Returns429_ACCOUNT_LOCKED`; `.ChangePassword_RevokesOtherRefreshTokens`; `.RefreshReuse_RevokesTokenFamily`; `.Register_ConfirmPasswordMismatch_Returns400`; `.Register_DoesNotPersistGender`.

---

#### A5 · Profile access for all roles and leaderboard preference

**Status:** [x] Done

**What to do:** Make `GET /users/me` and `PUT /users/profile` available to `Student`, `Parent`, `Admin`, and `Reviewer` with role-aware fields.

- All roles may update `fullName` and optional `gender`; only students see and update `leaderboardOptIn`.
- Keep `GET /users/me/linking-code` and `DELETE /users/me` student-only.
- Return `leaderboardOptIn = true` for a student with a profile; do not fall back to `false` when the profile exists.

**Files to change:** `src/CodeBac.WebApi/Controllers/UsersController.cs`; `src/CodeBac.Application/DTOs/Progress/UserProfileDto.cs`; `src/CodeBac.Domain/Entities/StudentProfile.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/UserConfiguration.cs`.

**Dependencies:** A3, A4.

**Acceptance criteria:** All four roles can read and update their own profile; non-students cannot set student-only fields; a new student is on the leaderboard by default; opting out removes them.

**Tests:** `ProfileRbacTests` (four roles × read/update); `ProfileTests.NonStudent_CannotSetLeaderboardOptIn`; `LeaderboardTests.NewStudent_ParticipatesByDefault`; `LeaderboardTests.OptOut_RemovesStudentFromBothBoards`.

---

#### A6 · API conventions pass

**Status:** [x] Done

**What to do:** Standardise list responses, pagination, correlation, and JSON conventions.

- Every list response is `{ items, page, pageSize, totalCount }`.
- Enforce `pageSize <= 100`; return `400 VALIDATION_ERROR` above the cap rather than silently clamping.
- Add `X-Correlation-Id` to every response and forward it to AI and runner calls.
- Use camelCase JSON and ISO-8601 UTC timestamps.
- Use one shared pagination helper; remove per-controller copies.
- Serve `GET /code/languages` from configuration or runner metadata and remove the hardcoded list.

**Files to change:** new `src/CodeBac.Application/Common/PagedResult.cs`; `GlossaryController.cs`, `CommunityController.cs`, `AdminController.cs`, `GamificationController.cs`, `ProgressController.cs`, `CodeController.cs`; `src/CodeBac.WebApi/Program.cs`; `src/CodeBac.WebApi/Middleware/CorrelationIdMiddleware.cs` and its registration; `appsettings.json`.

**Dependencies:** A3.

**Acceptance criteria:** Every list endpoint uses `PagedResult`; `pageSize=101` returns `400 VALIDATION_ERROR`; correlation ID is echoed and forwarded; supported code languages come from configuration or runner metadata, not a hardcoded list.

**Tests:** `PaginationContractTests` over every list endpoint; `PaginationTests.PageSize_AboveCap_IsRejected`; `CorrelationTests.CorrelationId_ForwardedToAiAndRunner` with fake handlers; `ApiConventionTests.CodeLanguages_AreConfigurable`.

---

#### A7 · Idempotency keys for write paths

**Status:** [x] Done

**What to do:** Accept an optional `Idempotency-Key` header on write endpoints and guarantee one side effect per key.

- Store `(scope, key, request_hash, status_code, response_body, created_at)` with a unique index on `(scope, key)`.
- Replay the original status and body for a duplicate key with the same request hash.
- Return `409 IDEMPOTENCY_KEY_REUSED` when the same key is used with a different payload.
- Add a periodic cleanup job with a configurable retention policy.

**Files to change:** new `src/CodeBac.Domain/Entities/IdempotencyRecord.cs`; new `src/CodeBac.Infrastructure/Persistence/Configurations/IdempotencyConfiguration.cs`; new migration `*_AddIdempotencyKeys.cs`; new `src/CodeBac.Application/Interfaces/IIdempotencyService.cs` and its Infrastructure implementation; `ExercisesController.cs` (`POST /exercises/{id}/submit`); `QuizzesController.cs`; `MockExamsController.cs`; every endpoint that creates points.

**Dependencies:** A1, A3.

**Acceptance criteria:** A duplicate submit with the same key returns the identical status and body and awards points once; concurrent duplicates produce one side effect; a different payload with the same key is rejected.

**Tests:** `IdempotencyTests.ExerciseSubmit_Replay_ReturnsOriginalResponse`; `.QuizSubmit_Replay_DoesNotDoubleAward`; `.SameKey_DifferentPayload_Returns409`; `.ConcurrentDuplicates_OneSideEffect` (extends `ConcurrencyRaceTests`).

---

#### A8 · Content revision identity: nullable `content_id`

**Status:** [x] Done

**What to do:** Make the revision identity nullable and remove the `Guid.Empty` sentinel.

- `ContentRevision.EntityId` → `Guid?`; column `content_id` nullable; no foreign key, matching §14.
- Migration: `AlterColumn<Guid>(nullable: true)`; `UPDATE "CONTENT_REVISIONS" SET content_id = NULL WHERE content_id = '00000000-0000-0000-0000-000000000000'`.
- New-content drafts use `EntityId = null`.
- `RevisionNumber` is `max(revision_number) + 1` per `(content_type, content_id)` under a transaction-scoped advisory lock. Build a stable lock key that maps a `NULL` content id to a dedicated new-content bucket; a `NULL` content id gets its number at approval.
- Approval: `null` creates the entity, generates the ID, assigns `revision.EntityId`, and applies the snapshot; populated updates the existing entity.
- Validate snapshots before persisting; reject `Guid.Empty` explicitly.

**Files to change:** `src/CodeBac.Domain/Entities/ContentRevision.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/GovernanceConfiguration.cs`; `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.WebApi/Controllers/ReviewController.cs`; new migration `*_MakeContentRevisionContentIdNullable.cs`; `src/CodeBac.Application/DTOs/Review/RevisionDtos.cs`.

**Dependencies:** A2c.

**Acceptance criteria:** A new-content revision persists with `content_id = NULL` and is visible to admin and reviewer; approval creates exactly one entity, sets `content_id`, and is idempotent (second approve → `409 REVISION_NOT_PENDING`); no code writes `Guid.Empty` for a revision; existing update revisions still work.

**Tests:** `ContentRevisionTests.NewDraft_AllowsNullContentId`; `.Approval_CreatesEntity_AndAssignsContentId`; `.DoubleApproval_Returns409`; `.Migration_BackfillsGuidEmptyToNull`; `.RevisionNumber_IsMonotonic_PerContent`.

---

#### A9 · AI service contract and mock (RAG Tutor & proxies)

**Status:** [x] Done

**What to do:** Freeze the backend-owned AI contract and ship a deterministic fake so the AI team is not blocking. Note that `codebac-ai` provides the RAG Tutor (`POST /tutor/ask` and `GET /lessons`); personalization and recommendations are **not** part of the AI service and are handled purely by backend calculations (`WeakTopicService` / `D1`).

**Contract to fix now (§15.7):**

| Call | Request | Response |
|---|---|---|
| `POST /tutor/ask` (RAG Tutor on `codebac-ai`) | `{ message, history[], weakTopics[], lessonId?, language }` | `{ answer, sources[{ sourceType, sourceId, title }], outOfScope }` |
| `GET /lessons` (indexed lessons on `codebac-ai`) | — | `{ lessons[] }` |
| `POST /internal/code-review` | `{ exerciseStatement, language, sourceCode, testResults }` | `{ feedback }` |
| `POST /internal/hint` | `{ exerciseStatement, sourceCode?, hintNumber, language }` | `{ hint }` |
| `POST /internal/generate-questions` | `{ lessonId, count, difficulty }` | `{ questions[] }` |
| `POST /internal/index` | `{ sourceType, sourceId, text, metadata }` | `{ chunksIndexed }` |
| `GET /internal/health` | — | `{ ok }` |

**Protocol rules:** shared secret in `X-Internal-Key` (from configuration, never logged); `X-Correlation-Id` forwarded; bounded timeout from configuration; errors use the same Problem Details shape; the backend never trusts AI output — validate IDs, cap lengths, and persist sources with the interaction.

**Mock requirements:** deterministic tutor answer with two sources and a forced `outOfScope` mode; hint text differs for hint 1 and hint 2 and the fake can be forced to fail; question generation returns two valid drafts; code review returns feedback and can be forced to fail.

**Files to change:** `src/CodeBac.Application/Interfaces/IAiService.cs`; new/updated `src/CodeBac.Application/DTOs/Ai/*` (`TutorRequestDto`, `TutorResponseDto`, `TutorSourceDto`, `HintRequestDto`, `HintResponseDto`, `CodeReviewRequestDto`, `CodeReviewResponseDto`, `GenerateQuestionsRequestDto`, `GeneratedQuestionDto`, `IndexContentRequestDto`, `IndexContentResponseDto`); `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.WebApi/Program.cs`; `src/CodeBac.WebApi/Extensions/ServiceCollectionExtensions.cs`; `tests/CodeBac.IntegrationTests/Fakes/FakeAiService.cs` and `FakeAiHandler.cs`; `artifacts/ai-contract/README.md` with JSON examples.

**Dependencies:** A3.

**Acceptance criteria:** `IAiService` exposes typed methods for the tutor and remaining AI proxy calls (with zero recommendations AI dependency); the backend compiles and all existing AI paths use the typed client; with `AiService:BaseUrl` unset, tutor and hint paths degrade gracefully; the fake server is reusable by Phase D integration tests.

**Tests:** `AiContractTests.Tutor_RequestResponse_RoundTrips`; `.Tutor_OutOfScope_And_Sources_AreParsed`; `.Hint_HintNumber1_And_2_Differ`; `.GenerateQuestions_ReturnsDrafts`; `.Timeout_Returns503_OrFallback`; `.InternalKey_And_CorrelationId_AreSent`.

**Phase A gate:** A1–A9 tests green; build 0 warnings and 0 errors; one clean-database migration run; a smoke test of register → login → profile against the fake AI.

---

### Phase B — Business rules and points

#### B1 · Exercise terminal states and `Attempted`

**Status:** [x] Done

**What to do:** Add the derived exercise state machine `NotStarted → InProgress → Solved` or `Attempted`.

- `Attempted` means all 5 submissions were consumed and none was correct (spec §9.3).
- `GET /exercises/{id}` returns `status`, `submissionsUsed`, `submissionsRemaining`, and `hintsUsed`.
- A sixth submission returns `409 ATTEMPT_LIMIT_REACHED` and consumes no attempt.
- The first correct submission locks `Solved`; later submissions never change it.
- Hidden test data is never returned to the student.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Application/DTOs/Exercises/ExerciseDetailDto.cs`, `SubmissionDto.cs`; `src/CodeBac.Domain/Entities/Exercise.cs`, `ExerciseSubmission.cs`, `Progress.cs`; `ProgressStatus` handling.

**Dependencies:** A2c, A3.

**Acceptance criteria:** Every transition is reachable and tested; a sixth attempt is rejected without consuming quota; `Solved` is immutable; reference-solution unlock follows `Attempted`; hidden tests never appear in a response.

**Tests:** `ExerciseStateTests` for `NotStarted → InProgress → Solved`, five failures → `Attempted`, sixth → 409, solution unlock after `Attempted`, and hidden test data absence.

---

#### B2 · Lesson completion per §9.1

**Status:** [x] Done

**What to do:** Implement the final lesson rule and the strict points rule.

- **Progression:** mark the lesson `Completed` when every non-deleted exercise is `Solved` **or** `Attempted`. This is what unlocks the next lesson.
- **Progress status:** keep `ProgressStatus` as `NotStarted / InProgress / Completed`; `Completed` means "finished for progression", not "all points earned".
- **Exercise points:** award 20 points only on the first correct submission that makes an exercise `Solved`. `Attempted` awards 0.
- **Lesson bonus:** award 10 points **only when every exercise is `Solved`**. If any exercise is `Attempted`, withhold the bonus.
- **`Attempted` is final:** all 5 submissions are used and a further one returns `409`, so the exercise can never become `Solved`. Its 20 points and the lesson bonus are not awarded later.
- Set `CompletionPercentage = round(solvedDistinct / totalExercises * 100, 1)` while `InProgress`; set `100` when `Completed`.
- Extract one shared `LessonCompletionService` and points helper; remove duplicated `solvedCount >= totalExercises` logic.
- Manual completion remains available only for lessons with no exercises and awards 10 points once.

**Scoring matrix:**

| Lesson state | Progress status | Next lesson unlocked | Exercise points | Lesson bonus |
|---|---|---|---|---|
| No exercises; manual complete | `Completed` | Yes | — | 10 |
| All exercises `Solved` | `Completed` | Yes | 20 per exercise | 10 |
| Some `Solved`, some `Attempted` | `Completed` | Yes | 20 per solved exercise | 0 |
| At least one untouched exercise | `InProgress` | No | 20 per solved exercise | 0 |

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`, `LessonsController.cs`; new shared `LessonCompletionService` under `src/CodeBac.Application/Services/` or `src/CodeBac.Infrastructure/Services/`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`.

**Dependencies:** B1, A7.

**Acceptance criteria:** The scoring matrix is enforced exactly; a lesson completed with at least one `Attempted` exercise unlocks the next lesson but awards no lesson bonus; an `Attempted` exercise never becomes `Solved`; retries never double-award.

**Tests:** `LessonCompletionTests.AllSolved_AwardsLessonBonus`; `.SomeAttempted_CompletesWithoutBonus`; `.UntouchedExercise_StaysInProgress`; `.PartialCompletion_Is80Percent`; `.AllAttempted_CompletesForProgression`; `.RetryFinalSubmission_DoesNotDoubleAward`; `.NoExerciseManualCompletion_AwardsTen`.

---

#### B3 · Quiz score policy and points

**Status:** [x] Done

**What to do:** Implement the counted-score policy and idempotent quiz points.

- Compute and persist or derive `countedScore` with `Highest` or `Latest` across completed attempts, mirroring mock exams.
- Return `score`, `maxScore`, `countedScore`, `scorePolicy`, `attemptNo`, `attemptsRemaining`, `pointsAwarded`, and `weakTopics`.
- Award 5 points per correct answer in the counted attempt, once per question, with ledger key `quizq:{quizId}:{questionId}`.
- No clawback: a later lower `Latest` score never removes points; a retake never re-awards a question.
- Keep the three-attempt quota and expiry rules.

**Files to change:** `src/CodeBac.WebApi/Controllers/QuizzesController.cs`; `src/CodeBac.Domain/Entities/QuizAttempt.cs`, `QuizAnswer.cs`, `PointsTransaction.cs`; `src/CodeBac.Application/DTOs/Assessments/QuizResultDto.cs`; `src/CodeBac.Application/Options/AssessmentOptions.cs`; `src/CodeBac.WebApi/appsettings.json`.

**Dependencies:** A2c, A7.

**Acceptance criteria:** `Highest` and `Latest` both match their definitions; only correct questions in the counted attempt can award; a retry or concurrent duplicate awards once; a fourth attempt returns 409; points never decrease.

**Tests:** `QuizPolicyTests.Highest_ImprovedAttemptCounted`; `.Latest_LastAttemptCounted`; `.Retry_NoDoubleAward`; `.ConcurrentSubmit_OneAward`; `.PointsAreFivePerCorrect`; `.WrongAndUnanswered_AwardNothing`; `.CountedScoreMatchesPolicy`; `.FourthAttempt_Returns409`.

---

#### B4 · AI review trigger only on correct submission

**Status:** [x] Done

**What to do:** Enqueue AI code review only when the submission is correct; keep `ai_feedback = PENDING` until the worker finishes; preserve worker idempotency and retry behaviour.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackQueue.cs`, `AiFeedbackWorker.cs`; `src/CodeBac.Domain/Entities/ExerciseSubmission.cs`.

**Dependencies:** B1, A9.

**Acceptance criteria:** A failing submission never enqueues; a correct one does; a retried request does not duplicate feedback; the worker records a final state.

**Tests:** `AiFeedbackTests.WrongSubmission_DoesNotEnqueue`; `.CorrectSubmission_EnqueuesOnce`; `.Retry_DoesNotDuplicate`; `.Worker_RecordsFinalState`.

---

#### B5 · Progressive hints: AI, authored fallback, maximum 2

**Status:** [x] Done

**What to do:** Add the hint-consumption ledger and the two-step hint flow.

- Dedicated `STUDENT_HINT_CONSUMPTIONS` table: `student_id`, `exercise_id`, `hint_number`, `status` (`Pending`/`Consumed`/`Refunded`), `consumed_at`, `idempotency_key`, plus a partial unique index on `(student_id, exercise_id, hint_number) WHERE status IN ('Pending','Consumed')`.
- Hint 1 then hint 2, in order; no skipping.
- AI `/internal/hint` is primary (wired here through the A9 typed client); an authored `HINTS` row is the fallback; if neither exists, return `503 AI_UNAVAILABLE`.
- A third request returns `409 HINT_LIMIT_REACHED`.
- A failed AI call refunds the reservation so the student can retry.
- Count hints from the table, never from `AI_INTERACTIONS.Prompt` strings.

**Files to change:** new `src/CodeBac.Domain/Entities/StudentHintConsumption.cs`; new `src/CodeBac.Infrastructure/Persistence/Configurations/HintConfiguration.cs`; new migration `*_AddHintConsumptions.cs`; `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; new `src/CodeBac.Application/Services/HintService.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.Application/DTOs/Exercises/HintResponseDto.cs`; `src/CodeBac.WebApi/appsettings.json`.

**Dependencies:** B1, A9.

**Acceptance criteria:** Hint 1 and 2 differ; the AI path returns a hint; the third request is rejected; an AI failure uses the authored hint or returns 503; a refund allows retry; concurrency cannot exceed two consumptions; the exercise detail exposes the hint count.

**Tests:** `HintTests.AiPath_ReturnsHint`; `.FirstAndSecondDiffer`; `.AiFailure_DoesNotBurnQuota`; `.ThirdRequest_Returns409`; `.AiFailure_UsesAuthoredHint`; `.BothMissing_Returns503`; `.Refund_AllowsRetry`; `.ThreeConcurrentRequests_OnlyTwoConsume`; `.HintCount_IsExposed`.

---

#### B6 · Attempt expiry consistency

**Status:** [x] Done

**What to do:** Make abandoned quiz attempts expire without requiring a request.

- Generalise `MockExamExpirationWorker` into a shared `AttemptExpirationWorker` that seals both quiz and mock-exam attempts.
- An abandoned attempt seals to `Expired`, scores 0, and consumes quota.
- Expiry is committed before any 409 response for an expired attempt.
- The worker is idempotent.

**Files to change:** `src/CodeBac.Infrastructure/BackgroundJobs/MockExamExpirationWorker.cs` (generalise and rename to `AttemptExpirationWorker.cs`); `src/CodeBac.WebApi/Controllers/QuizzesController.cs`, `MockExamsController.cs`; `src/CodeBac.Domain/Entities/QuizAttempt.cs`, `MockExamAttempt.cs`.

**Dependencies:** B3.

**Acceptance criteria:** An abandoned quiz expires with score 0 and consumed quota; an expired attempt cannot be submitted; no request is needed to trigger expiry; repeated worker runs are safe.

**Tests:** `AttemptExpiryTests.AbandonedQuiz_Expires`; `.ScoreIsZero`; `.QuotaIsConsumed`; `.ExpiredAttempt_CannotSubmit`; `.Worker_IsIdempotent`.

---

#### B7 · Parent linking rules

**Status:** [x] Done

**What to do:** Enforce the parent-linking rules from §9.9.

- A code is single-use; one parent per student; a parent may link multiple students.
- Invalid codes return `INVALID_LINK_CODE`.
- Rate-limit link attempts per parent account and per IP (proposed default: 5 per 15 minutes, configurable); return `429` with `Retry-After`. This matters because codes do not expire.
- **No expiry.** Keep `expires_at` nullable for a future policy; the validity predicate is `is_used = false AND revoked_at IS NULL AND (expires_at IS NULL OR expires_at > now())`.
- Regeneration revokes every currently valid code for the student and inserts a new code with `expires_at = NULL`.
- Add the partial unique index `UX_PARENT_LINKING_CODES_active` on `student_id WHERE is_used = false AND revoked_at IS NULL`.

**Files to change:** `src/CodeBac.WebApi/Controllers/UsersController.cs`, `ParentController.cs`; `src/CodeBac.Domain/Entities/ParentLinkingCode.cs`, `ParentStudentRelationship.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/UserConfiguration.cs`; new migration `*_AddParentLinkingRevocation.cs`.

**Dependencies:** A2c, A3.

**Acceptance criteria:** A second use fails; a second parent cannot link to the same student; a parent can link two students; invalid codes return the specified error; an old unused code still links; regeneration revokes the prior code; repeated link attempts are blocked with 429.

**Tests:** `ParentLinkingTests.SecondUse_Fails`; `.SecondParent_FailsCleanly`; `.ParentCanLinkTwoStudents`; `.InvalidCode_ReturnsErrorCode`; `.OldCode_StillLinks`; `.Regenerate_RevokesPriorCode`; `.TooManyAttempts_Returns429`.

---

#### B8 · Leaderboard default: participate, opt out

**Status:** [x] Done

**What to do:** Make participation the default and exclusion explicit.

- Database default for `leaderboard_opt_in` is `true`; new student rows explicitly set `true`.
- Do not flip existing explicit opt-outs; only fix missing or null rows if any.
- Leaderboards exclude only `leaderboard_opt_in = false`.
- Add the caller's own rank to `GET /gamification/leaderboard`.

**Files to change:** `src/CodeBac.Domain/Entities/StudentProfile.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/UserConfiguration.cs`; new migration `*_FixLeaderboardDefault.cs`; `src/CodeBac.WebApi/Controllers/GamificationController.cs`, `UsersController.cs`.

**Dependencies:** A5.

**Acceptance criteria:** A new student appears on both boards; opt-out removes them; opt-in restores them; an existing opt-out survives the migration; the caller's rank is returned.

**Tests:** `LeaderboardTests.NewStudent_AppearsOnBothBoards`; `.OptOut_Removes`; `.OptIn_Restores`; `.Migration_PreservesExistingOptOut`; `.OwnRank_IsReturned`.

---

#### B9 · Points invariants audit

**Status:** [x] Done

**What to do:** Unify every point-awarding path behind one atomic ledger helper.

- One helper performs the ledger insert and the `STUDENT_PROFILES.total_points` increment atomically.
- Unique reason keys prevent duplicate awards.
- No path awards twice on retry, replay, or concurrency.

**Files to change:** all point-awarding paths in `LessonsController.cs`, `ExercisesController.cs`, `QuizzesController.cs`, `MockExamsController.cs`, `GamificationController.cs`; new shared ledger helper under `src/CodeBac.Infrastructure/Services/`; `src/CodeBac.Domain/Entities/PointsTransaction.cs`.

**Dependencies:** B2, B3.

**Acceptance criteria:** Every action awards exactly once; `total_points` equals the ledger sum; replay and concurrency leave one row per reason key.

**Tests:** parameterised `PointsInvariantTests` for lesson, exercise, quiz, and mock exam; `.ConcurrentDuplicate_OneAward`; `.TotalsMatchLedger`.

**Phase B gate:** every §9 rule has a passing test, including the B2 scoring matrix; no point path can double-award.

---

### Phase C — Student-facing endpoints, part 1

#### C1 · Submission history

**Status:** [x] Done

**What to do:** Add `GET /exercises/{id}/submissions` with the student's own history, newest first, paginated, and stripped of hidden test data.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Application/DTOs/Exercises/SubmissionDto.cs`; `src/CodeBac.Domain/Entities/ExerciseSubmission.cs`; `src/CodeBac.Application/Common/PagedResult.cs`.

**Dependencies:** B1, A6.

**Acceptance criteria:** A student sees only their own submissions; another student's `exerciseId` or submission returns 404; hidden test cases are absent; pagination caps apply.

**Tests:** `SubmissionHistoryTests.OwnHistory_IsReturned`; `.OtherStudent_Returns404`; `.HiddenTestData_IsAbsent`; `.Pagination_IsApplied`.

---

#### C2 · Submission review state

**Status:** [x] Done

**What to do:** Add `GET /exercises/{id}/submissions/{submissionId}/review` returning `pending`, `available`, or `unavailable` with the AI feedback when it exists.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackWorker.cs`; new `src/CodeBac.Application/DTOs/Exercises/SubmissionReviewDto.cs`.

**Dependencies:** C1, B4.

**Acceptance criteria:** Ownership mismatch returns 404; a queued review returns `pending`; a completed review returns `available` with feedback; a failed or missing review returns `unavailable` without an error.

**Tests:** `SubmissionReviewTests.PendingState`; `.AvailableWithFeedback`; `.UnavailableState`; `.Ownership_Returns404`.

---

#### C3 · Lesson summary

**Status:** [x] Done

**What to do:** Add `GET /lessons/{id}/summary` returning the summary cards; return 404 when the lesson is unpublished or soft-deleted.

**Files to change:** `src/CodeBac.WebApi/Controllers/LessonsController.cs`; `src/CodeBac.Domain/Entities/Summary.cs`; new `src/CodeBac.Application/DTOs/Curriculum/LessonSummaryContentDto.cs`.

**Dependencies:** A2c, B2.

**Acceptance criteria:** Published lessons return their summary; unpublished and soft-deleted lessons return 404; no draft content leaks.

**Tests:** `LessonSummaryTests.Published_IsReturned`; `.Unpublished_Returns404`; `.SoftDeleted_Returns404`.

---

#### C4 · Glossary detail and search

**Status:** [x] Done

**What to do:** Add `GET /glossary/{id}` and extend `GET /glossary` with `search` and `lessonId` filters, respecting soft delete.

**Files to change:** `src/CodeBac.WebApi/Controllers/GlossaryController.cs`; `src/CodeBac.Domain/Entities/GlossaryTerm.cs`, `LessonGlossaryTerm.cs`; `src/CodeBac.Application/DTOs/Curriculum/GlossaryTermDto.cs`; `GlossaryConfiguration.cs`.

**Dependencies:** A2c, A6.

**Acceptance criteria:** Detail returns 404 for missing or deleted terms; the lesson filter returns only linked terms; search is case-insensitive and Arabic-normalised; pagination applies.

**Tests:** `GlossaryTests.Detail_Returns404WhenMissing`; `.LessonFilter`; `.Search_IsNormalised`; `.SoftDeleted_IsExcluded`.

---

#### C5 · Quiz list and quota

**Status:** [x] Done

**What to do:** Add `GET /quizzes?lessonId=&unitId=` showing attempts used out of three and the best or latest score according to the configured policy. Add the spec route `POST /quizzes/{id}/attempts` as an alias of the current `/start` route.

**Files to change:** `src/CodeBac.WebApi/Controllers/QuizzesController.cs`; `src/CodeBac.Domain/Entities/Quiz.cs`, `QuizAttempt.cs`; new `src/CodeBac.Application/DTOs/Assessments/QuizListItemDto.cs`.

**Dependencies:** B3, A6.

**Acceptance criteria:** Filters work independently and together; quota display matches the policy; no answer keys are returned; both `POST /quizzes/{id}/attempts` and the `/start` alias create exactly one attempt.

**Tests:** `QuizListTests.FilterByLesson`; `.FilterByUnit`; `.QuotaDisplay`; `.NoAnswerKeys`; `.StartRouteAlias`.

---

#### C6 · Save quiz answers

**Status:** [x] Done

**What to do:** Add `PUT /quizzes/{id}/attempts/{attemptId}/answers` to save answers while an attempt is in progress.

**Files to change:** `src/CodeBac.WebApi/Controllers/QuizzesController.cs`; `src/CodeBac.Domain/Entities/QuizAnswer.cs`, `QuizAttempt.cs`; new `src/CodeBac.Application/DTOs/Assessments/SaveAnswersDto.cs`.

**Dependencies:** B3, B6, A7.

**Acceptance criteria:** A student can save only their own in-progress attempt; an expired attempt returns 409; repeated saves are idempotent; an unknown attempt returns 404.

**Tests:** `QuizAnswerSaveTests.OwnAttempt_Saves`; `.OtherStudent_Returns404`; `.Expired_Returns409`; `.RepeatedSave_IsIdempotent`.

---

#### C7 · Mock exam detail

**Status:** [x] Done

**What to do:** Add `GET /mock-exams/{id}` returning exam detail and questions without answer keys. Add the spec route `POST /mock-exams/{id}/attempts` as an alias of the current `/start` route.

**Files to change:** `src/CodeBac.WebApi/Controllers/MockExamsController.cs`; `src/CodeBac.Domain/Entities/MockExam.cs`, `MockExamQuestion.cs`; new `src/CodeBac.Application/DTOs/Assessments/MockExamDetailDto.cs`.

**Dependencies:** A2c.

**Acceptance criteria:** The response contains no `correctAnswer` or explanation fields; a missing exam returns 404; question order is stable; both `POST /mock-exams/{id}/attempts` and the `/start` alias create exactly one attempt.

**Tests:** `MockExamDetailTests.NoAnswerKeys`; `.Missing_Returns404`; `.QuestionOrder_IsStable`; `.StartRouteAlias`.

---

### Phase D — AI features, part 1

#### D1 · Recommendation pipeline (backend calculations only)

**Status:** [x] Done

**What to do:** Build the backend-only recommendation pipeline that feeds C9 without any external AI model.

- Compute weak topics via `WeakTopicService`, then select and rank candidate lessons from the same unit/lesson pool using deterministic backend rules (error rate severity, lesson order, excluding completed lessons).
- Persist rows in `LEARNING_RECOMMENDATIONS` with clear reason codes/messages.
- Recompute or refresh recommendations after quiz or mock-exam grading commits, without calling any external AI service.

**Files to change:** new `src/CodeBac.Application/Interfaces/IRecommendationService.cs` and its Infrastructure implementation; `src/CodeBac.WebApi/Controllers/QuizzesController.cs`, `MockExamsController.cs`, `ProgressController.cs`; `src/CodeBac.Domain/Entities/LearningRecommendation.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`; `src/CodeBac.WebApi/appsettings.json`.

**Dependencies:** B3.

**Acceptance criteria:** A weak topic produces at least one candidate; deterministic ranking persists rows in `LEARNING_RECOMMENDATIONS`; no external AI call is made; repeated grading does not duplicate rows; completed lessons are excluded.

**Tests:** `RecommendationTests.WeakTopic_ProducesCandidate`; `.DeterministicRanking_PersistsRows`; `.Retry_NoDuplicates`; `.CompletedLessons_Excluded`.

---

#### D2 · Tutor contract depth

**Status:** [x] Done

**What to do:** Send the full tutor request and persist the structured response.

- Send `lessonId`, `weakTopics[]`, `history[]`, and `language`.
- Parse `outOfScope` and structured `sources[]`.
- Persist sources with the interaction.
- Map timeout or unavailability to `503 AI_UNAVAILABLE` while keeping lesson and quiz flows alive.
- Send no PII to the AI service.

**Files to change:** `src/CodeBac.WebApi/Controllers/AiController.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.Domain/Entities/AiInteraction.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/AiConfiguration.cs`; `src/CodeBac.Application/DTOs/Ai/TutorDtos.cs`.

**Dependencies:** A9.

**Acceptance criteria:** Sources are persisted; out-of-scope answers are handled; timeouts return 503; history is included; no PII leaves the backend.

**Tests:** `TutorTests.Sources_ArePersisted`; `.OutOfScope_IsHandled`; `.Timeout_Returns503`; `.History_IsIncluded`; `.NoPii_IsSent`.

---

### Phase C — Student-facing endpoints, part 2

#### C8 · Tutor history

**Status:** [x] Done

**What to do:** Add `GET /ai/tutor/history?lessonId=&page=` returning the student's own interactions, paginated.

**Files to change:** `src/CodeBac.WebApi/Controllers/AiController.cs`; `src/CodeBac.Domain/Entities/AiInteraction.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/AiConfiguration.cs`; new `src/CodeBac.Application/DTOs/Ai/TutorHistoryDto.cs`.

**Dependencies:** D2, A6.

**Acceptance criteria:** Only the caller's interactions are returned; the lesson filter works; pagination caps apply; no PII or internal prompt text is exposed.

**Tests:** `TutorHistoryTests.OwnOnly`; `.LessonFilter`; `.Pagination`; `.NoInternalPromptLeak`.

---

#### C9 · Recommendations endpoint

**Status:** [x] Done

**What to do:** Add `GET /recommendations` returning the latest recommendations with reasons and a stable order.

**Files to change:** `src/CodeBac.WebApi/Controllers/ProgressController.cs`; `src/CodeBac.Domain/Entities/LearningRecommendation.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`; new `src/CodeBac.Application/DTOs/Progress/RecommendationDto.cs`.

**Dependencies:** D1, A6.

**Acceptance criteria:** Empty state returns an empty list, not an error; ordering is newest first; only the caller's rows are returned.

**Tests:** `RecommendationEndpointTests.EmptyState`; `.NewestFirst`; `.Ownership`.

---

#### C10 · Gamification dashboard

**Status:** [x] Done

**What to do:** Add `GET /gamification/me` returning points, current badge, next threshold, streak, and the caller's leaderboard rank. Expose `GET /gamification/points-history` as the spec name and keep `/points` as an alias.

**Files to change:** `src/CodeBac.WebApi/Controllers/GamificationController.cs`; `src/CodeBac.Domain/Entities/StudentProfile.cs`, `PointsTransaction.cs`, `Badge.cs`, `Streak.cs`; new `src/CodeBac.Application/DTOs/Gamification/GamificationMeDto.cs`.

**Dependencies:** B8, A6.

**Acceptance criteria:** Thresholds match the badge rules; a student without a profile gets a defined empty state; the own rank matches the leaderboard query; the points-history route works under both names.

**Tests:** `GamificationMeTests.PointsAndBadge`; `.NextThreshold`; `.NoProfile_EmptyState`; `.OwnRank`; `.PointsHistoryAlias`.

---

#### C11 · Community post detail

**Status:** [x] Done

**What to do:** Add `GET /community/posts/{id}` returning the post with answers in chronological order and the best answer pinned.

**Files to change:** `src/CodeBac.WebApi/Controllers/CommunityController.cs`; `src/CodeBac.Domain/Entities/CommunityPost.cs`, `CommunityAnswer.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/CommunityConfiguration.cs`; new `src/CodeBac.Application/DTOs/Community/PostDetailDto.cs`.

**Dependencies:** A2c, A6.

**Acceptance criteria:** A missing or deleted post returns 404; answers are chronological with the best answer first; pagination applies to long threads.

**Tests:** `CommunityPostDetailTests.NotFound`; `.BestAnswerPinned`; `.DeletedPost_Returns404`; `.ChronologicalAnswers`.

---

#### C12 · Community answer moderation

**Status:** [x] Done

**What to do:** Add `DELETE /community/answers/{id}` for admin moderation with a soft delete and audit entry.

**Files to change:** `src/CodeBac.WebApi/Controllers/CommunityController.cs`; `src/CodeBac.Domain/Entities/CommunityAnswer.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/CommunityConfiguration.cs`; `src/CodeBac.Domain/Entities/AuditLog.cs`.

**Dependencies:** A2c, A3.

**Acceptance criteria:** Admin only; a missing answer returns 404; the answer is soft-deleted and hidden from students; an audit row is written.

**Tests:** `CommunityModerationTests.AdminOnly`; `.Missing_Returns404`; `.SoftDeleted_IsHidden`; `.AuditRow_IsWritten`.

---

#### C13 · Unified search

**Status:** [x] Done

**What to do:** Add `GET /search?q=` searching lessons, glossary terms, and exercises, with results grouped by category.

**Files to change:** new `src/CodeBac.WebApi/Controllers/SearchController.cs` and `src/CodeBac.Application/Services/SearchService.cs`; `src/CodeBac.Application/DTOs/Search/SearchResultDto.cs`; `CurriculumConfiguration.cs`, `GlossaryConfiguration.cs`, `ExerciseConfiguration.cs`.

**Dependencies:** A2c, A6.

**Acceptance criteria:** An empty query returns `400 VALIDATION_ERROR`; results are categorised; soft-deleted content is excluded; the query meets the §NFR latency target.

**Tests:** `SearchTests.EmptyQuery`; `.Categorisation`; `.SoftDeleted_IsExcluded`; `.LatencyBudget`.

---

#### C14 · Progress overview

**Status:** [x] Done

**What to do:** Add `GET /progress/overview` as the canonical progress summary: overall, per-unit, points, streak, and badges.

**Files to change:** `src/CodeBac.WebApi/Controllers/ProgressController.cs`; `src/CodeBac.Domain/Entities/Progress.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`; new `src/CodeBac.Application/DTOs/Progress/ProgressOverviewDto.cs`.

**Dependencies:** B2, A6.

**Acceptance criteria:** Overall and per-unit values match the underlying progress rows; points match the ledger; a new student gets a zeroed but valid response.

**Tests:** `ProgressOverviewTests.MatchesProgressRows`; `.PointsMatchLedger`; `.NewStudent_Zeroed`.

---

#### C15 · Parent dashboard alias

**Status:** [x] Done

**What to do:** Add `GET /parent/students/{id}/dashboard` as a read-only alias of the progress overview.

**Files to change:** `src/CodeBac.WebApi/Controllers/ParentController.cs`; reuse `src/CodeBac.Application/DTOs/Progress/ProgressOverviewDto.cs`.

**Dependencies:** C14, B7.

**Acceptance criteria:** Parent-only; a parent can see only linked students; the payload equals `GET /progress/overview` for that student; no mutation is possible through the alias.

**Tests:** `ParentDashboardTests.ParentOnly`; `.LinkedStudentOnly`; `.PayloadMatchesProgressOverview`; `.NoMutations`.

**Phase C gate:** every endpoint has at least one success test, one auth or ownership test, and one not-found or validation test.

---

### Phase E — Admin content governance and review pipeline

Build one vertical slice first (lesson), then replicate through the registry. Every descriptor task is a separate PR.

#### E1 · Content type registry and lesson descriptor

**Status:** [x] Done

**What to do:** Create the content-type registry and the lesson descriptor as the reference implementation.

- Define a descriptor contract that can validate a JSON snapshot, create an entity from a snapshot, and update an existing entity.
- Register the lesson descriptor and resolve it by type.
- Reject invalid snapshots before a revision is created.
- Unsupported types return `400 VALIDATION_ERROR`.

**Files to change:** new `src/CodeBac.Infrastructure/ContentManagement/` (`IContentTypeDescriptor.cs`, `ContentTypeRegistry.cs`, `SnapshotValidator.cs`, `Descriptors/LessonDescriptor.cs`); DI registration in `ServiceCollectionExtensions.cs`; `src/CodeBac.Application/DTOs/Review/RevisionDtos.cs`.

**Dependencies:** A2c, A8.

**Acceptance criteria:** The registry resolves `lesson`; a valid lesson snapshot validates, creates, and updates; a missing or extra required field is rejected; an unsupported type returns 400.

**Tests:** `ContentRegistryTests.ResolvesLesson`; `.UnsupportedType_Returns400`; `LessonDescriptorTests.ValidSnapshot_Creates`; `.MissingField_IsRejected`; `.UpdateFromSnapshot`.

---

#### E2 · Descriptors: subjects, units, glossary

**Status:** [x] Done

**What to do:** Add descriptors for `subjects`, `units`, and `glossary` using the E1 contract.

**Files to change:** `src/CodeBac.Infrastructure/ContentManagement/Descriptors/SubjectDescriptor.cs`, `UnitDescriptor.cs`, `GlossaryDescriptor.cs`; registry registration; related snapshot DTOs.

**Dependencies:** E1.

**Acceptance criteria:** Each descriptor validates, creates, and updates its type; required relationships (unit → subject, glossary → lesson links) are checked; registry resolution works.

**Tests:** `SubjectDescriptorTests`; `UnitDescriptorTests`; `GlossaryDescriptorTests` (valid, missing field, create, update).

---

#### E3 · Descriptors: resources, summaries, questions

**Status:** [x] Done

**What to do:** Add descriptors for `resources`, `summaries`, and `questions`.

**Files to change:** `src/CodeBac.Infrastructure/ContentManagement/Descriptors/ResourceDescriptor.cs`, `SummaryDescriptor.cs`, `QuestionDescriptor.cs`; registry registration; related snapshot DTOs.

**Dependencies:** E1.

**Acceptance criteria:** Each descriptor validates, creates, and updates; question options are created and replaced atomically; a question without options is rejected.

**Tests:** `ResourceDescriptorTests`; `SummaryDescriptorTests`; `QuestionDescriptorTests` (valid, missing options, create, update).

---

#### E4 · Descriptors: exercises, quizzes, mock exams

**Status:** [x] Done

**What to do:** Add descriptors for `exercises`, `quizzes`, and `mock-exams`.

**Files to change:** `src/CodeBac.Infrastructure/ContentManagement/Descriptors/ExerciseDescriptor.cs`, `QuizDescriptor.cs`, `MockExamDescriptor.cs`; registry registration; related snapshot DTOs.

**Dependencies:** E1.

**Acceptance criteria:** Each descriptor validates, creates, and updates; exercise test cases and quiz/mock-exam questions are handled as nested collections; invalid nested data is rejected.

**Tests:** `ExerciseDescriptorTests`; `QuizDescriptorTests`; `MockExamDescriptorTests` (valid, invalid nested data, create, update).

---

#### E5 · Admin content read

**Status:** [x] Done

**What to do:** Add `GET /admin/content/{type}?status=&page=` for Admin and Reviewer, including pending, published, and deleted rows, with pagination and filters.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Application/DTOs/Review/RevisionDtos.cs`; `ContentTypeRegistry`.

**Dependencies:** E1, A6.

**Acceptance criteria:** Status filters work; pagination caps apply; deleted rows are visible only through the admin surface; unsupported types return 400.

**Tests:** `AdminContentReadTests.Filters`; `.Pagination`; `.DeletedRowsVisibleToAdmin`; `.UnsupportedType_Returns400`.

---

#### E6 · Admin content create

**Status:** [x] Done

**What to do:** Add `POST /admin/content/{type}` that validates the snapshot and creates a **pending revision only** with `content_id = NULL`. No live row is created.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `ContentTypeRegistry`; `src/CodeBac.Domain/Entities/ContentRevision.cs`; `RevisionDtos.cs`.

**Dependencies:** E1, E5, A8.

**Acceptance criteria:** No student-visible content exists before approval; the revision persists with `content_id = NULL`; a validation failure creates no revision.

**Tests:** `AdminContentCreateTests.NoLiveRowBeforeApproval`; `.NullContentId_IsPersisted`; `.ValidationFailure_NoRevision`.

---

#### E7 · Admin content update

**Status:** [x] Done

**What to do:** Add `PUT /admin/content/{type}/{id}` that creates a pending revision with `content_id = id` while the published row stays unchanged.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `ContentTypeRegistry`; `ContentRevision.cs`; `RevisionDtos.cs`.

**Dependencies:** E6.

**Acceptance criteria:** A revision is created; the live row is unchanged; `revision_number` increments per content item; an unknown id returns 404.

**Tests:** `AdminContentUpdateTests.RevisionCreated`; `.LiveRowUnchanged`; `.RevisionNumberIncrements`; `.UnknownId_Returns404`.

---

#### E8 · Admin content soft delete

**Status:** [x] Done

**What to do:** Add `DELETE /admin/content/{type}/{id}` that sets `IsDeleted`, `DeletedAt`, and `DeletedBy`, hides the row from student views, and writes an audit entry.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Domain/Common/ISoftDeletable.cs`; entity configurations; `src/CodeBac.Domain/Entities/AuditLog.cs`.

**Dependencies:** E7, A2c.

**Acceptance criteria:** The row is hidden from students and visible to admins; the audit row is written; a second delete is idempotent.

**Tests:** `AdminSoftDeleteTests.HiddenFromStudents`; `.VisibleToAdmin`; `.AuditWritten`; `.Idempotent`.

---

#### E9 · Admin content restore

**Status:** [x] Done

**What to do:** Add `POST /admin/content/{type}/{id}/restore` to clear the soft-delete fields and write an audit entry.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; entity configurations; `AuditLog.cs`.

**Dependencies:** E8.

**Acceptance criteria:** Restored content is visible again; restore is idempotent; an audit row is written.

**Tests:** `AdminRestoreTests.RestoredContent_IsVisible`; `.IdempotentRestore`; `.AuditWritten`.

---

#### E10 · Revision numbering and submit

**Status:** [x] Done

**What to do:** Add `POST /admin/revisions/{id}/submit` to move `Draft → PendingReview` after validation.

- `revision_number` is monotonic per `(content_type, content_id)` under `pg_advisory_xact_lock`.
- A `NULL` content id is allowed and gets its number at approval.
- Invalid snapshots are blocked; non-owners are forbidden.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`, `ReviewController.cs`; `src/CodeBac.Domain/Entities/ContentRevision.cs`; `ContentTypeRegistry`; `RevisionDtos.cs`.

**Dependencies:** E6, E7, A8.

**Acceptance criteria:** A valid draft moves to `PendingReview`; an invalid snapshot is blocked; a non-owner gets 403; revision numbers never collide.

**Tests:** `RevisionSubmitTests.ValidDraft_MovesToPendingReview`; `.InvalidSnapshot_IsBlocked`; `.NonOwner_Returns403`; `.RevisionNumbers_AreMonotonic`.

---

#### E11a · Approval for all content types

**Status:** [x] Done

**What to do:** - Expand `ApplySnapshotAsync` from `lesson/exercise/question` to every registered type.
- Approval creates the entity when `content_id` is `NULL` (assign the generated id) or updates it when populated, in one transaction with `ContentReview` and `AuditLog`.
- A second approval returns `409 REVISION_NOT_PENDING`.

**Files to change:** `ReviewController.cs`, `ContentManagement/*`, `RevisionDtos.cs`, `ContentReview.cs`, `AuditLog.cs`.

**Dependencies:** E10, E2, E3, E4.

**Acceptance criteria:** Every content type completes create → submit → approve; new-content approval creates exactly one row; update approval does not duplicate; a second approval is rejected.

**Tests:** `ReviewPipelineTests` parameterised over all ten types; `.DoubleApproval_Returns409`.

---

#### E11b · Revision diff

**Status:** [x] Done

**What to do:** `GET /review/revisions/{id}` returns a diff against the published version; a new item shows every field as added.

**Files to change:** `ReviewController.cs`, `ContentManagement/*`, `RevisionDtos.cs`.

**Dependencies:** E11a.

**Acceptance criteria:** The diff is correct for new and updated content of every type.

**Tests:** `ReviewDiffTests`.

---

#### E11c · Re-index marker

**Status:** [x] Done

**What to do:** On approval, insert a `CONTENT_REINDEX_QUEUE` row for the AI RAG pipeline in the same transaction.

**Files to change:** New `ContentReindexQueue.cs`, `GovernanceConfiguration.cs`, `ReviewController.cs`, new migration `*_AddContentReindexQueue.cs`.

**Dependencies:** E11a.

**Acceptance criteria:** Each approval writes exactly one marker; a rolled-back approval writes none.

**Tests:** `ReindexMarkerTests`.

---

#### E12 · Request-changes and resubmit

**Status:** [x] Done

**What to do:** Rename `POST /review/revisions/{id}/reject` to `/request-changes` (keep the old route as an alias) and require a comment. Add `PUT /admin/revisions/{id}` for resubmission only when changes were requested.

**Files to change:** `src/CodeBac.WebApi/Controllers/ReviewController.cs`, `AdminController.cs`; `RevisionDtos.cs`; `ContentRevision.cs`.

**Dependencies:** E11a.

**Acceptance criteria:** A request-changes without a comment returns 400; resubmission is allowed only in `ChangesRequested`; other states return 409; the snapshot is revalidated; every content type completes submit → request changes → resubmit → approve.

**Tests:** `RequestChangesTests.CommentRequired`; `.ResubmitOnlyWhenRequested`; `.OtherStates_Return409`; `.SnapshotRevalidated`; `.FullCycle_AllTypes`.

---

#### E13 · Audit log read

**Status:** [x] Done

**What to do:** Add `GET /admin/audit-log?page=` and ensure every admin and review action writes an `AuditLog` row with the correlation id.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Domain/Entities/AuditLog.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/GovernanceConfiguration.cs`; new `src/CodeBac.Application/DTOs/Review/AuditLogDto.cs`.

**Dependencies:** E8, E9, E10, E11a, E12.

**Acceptance criteria:** The log is paginated; every action type is represented; the correlation id is present; only Admin can read it.

**Tests:** `AuditLogTests.Pagination`; `.ActionCoverage`; `.CorrelationPresent`; `.AdminOnly`.

---

#### E14 · Reviewer administration

**Status:** [x] Done

**What to do:** Complete the admin user surface: user listing with role filtering, the three account-status routes, and Reviewer provisioning.

**User listing**
- Extend the existing `GET /admin/users` with a `role` filter (`student`, `parent`, `admin`, `reviewer`) alongside the existing `search`.
- Return the effective status (`active`, `suspended`) so the UI can render the correct action.
- Apply the A6 pagination contract (`pageSize <= 100`, envelope shape).

**Account status routes**
- Add `POST /admin/users/{id}/suspend`, `POST /admin/users/{id}/ban`, and `POST /admin/users/{id}/reactivate`.
- Keep the existing `PATCH /admin/users/{id}/status` as an alias so current clients do not break.
- Suspend and ban both set `is_active = false`; reactivate sets `is_active = true`. The spec gives both routes the same effect for this MVP (§15.5 admin route table; the `USERS` gap note records that a fine-grained ban reason is not modelled); a future distinction can add a reason column without changing the routes.
- A suspended or banned account still receives `403 ACCOUNT_SUSPENDED` at login (A4).
- Reject self-suspension and self-ban with `400 VALIDATION_ERROR`.
- Unknown user returns 404; an unknown role filter returns `400 VALIDATION_ERROR`.
- Every status change writes an `AuditLog` row with the target user, the action, and the correlation id.

**Reviewer provisioning**
- Add `POST /admin/users/{id}/promote-reviewer` and `POST /admin/reviewers` to create Reviewer accounts without public registration.
- Reviewers may review revisions but not create, update, or delete content directly.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs` (extract the inline `AdminUserDto`/`UpdateUserStatusRequest` records); new `src/CodeBac.Application/DTOs/Admin/AdminUserDto.cs` and `CreateReviewerDto.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/UserConfiguration.cs`; Identity role setup in `ServiceCollectionExtensions.cs`; `UserManager` usage; `AuditLog.cs`.

**Dependencies:** A4, A5.

**Acceptance criteria:** Each role filter returns only that role and combines correctly with `search`; each status route flips `is_active` and writes exactly one audit row; an admin cannot suspend or ban themselves; a deactivated account is refused at login with `ACCOUNT_SUSPENDED`; the legacy `PATCH /admin/users/{id}/status` still works; the Reviewer role is assigned and usable; duplicate promotion is idempotent; a reviewer cannot create, update, or delete content; only Admin can reach any of these routes.

**Tests:** `ReviewerAdminTests.Promote_AssignsRole`; `.DuplicatePromotion_Idempotent`; `.ReviewerCannotEditContent`; `.AdminOnly`; `AdminUserTests.RoleFilter`; `.RoleFilter_CombinedWithSearch`; `.UnknownRole_Returns400`; `.Suspend_SetsInactive_AndAudits`; `.Ban_SetsInactive_AndAudits`; `.Reactivate_SetsActive_AndAudits`; `.SelfSuspend_Returns400`; `.SuspendedUser_LoginReturns403`; `.LegacyStatusRoute_StillWorks`.

---

#### E15 · Admin transactionality and concurrency

**Status:** [x] Done

**What to do:** Make approval atomic and concurrency-safe.

- One transaction covers snapshot apply, `ContentReview`, and `AuditLog`.
- Use an advisory lock per revision.
- A concurrent double approval produces one winner; the loser gets `409 REVISION_NOT_PENDING`.
- An injected mid-transaction failure leaves no partial rows.

**Files to change:** `src/CodeBac.WebApi/Controllers/ReviewController.cs`; `src/CodeBac.Infrastructure/ContentManagement/*`; transaction helpers in `src/CodeBac.Infrastructure/Persistence/CodeBacDbContext.cs`.

**Dependencies:** E11a, E12.

**Acceptance criteria:** Double approval has one winner; no partial writes on failure; concurrent approvals cannot publish twice.

**Tests:** extend `ConcurrencyRaceTests`; `AdminTransactionTests.Rollback_LeavesNoPartialRows`; `.ConcurrentApprove_OneWinner`.

---

#### E16 · Admin surface regression matrix

**Status:** [x] Done

**What to do:** Add the cross-type regression matrix covering RBAC, validation, publish gating, restore, audit, diff, and request-changes for all ten types. This complements, and does not replace, the per-task tests.

**Files to change:** `tests/CodeBac.IntegrationTests/AdminSurfaceMatrixTests.cs`; test fixtures for admin and reviewer identities; documentation of the matrix in `docs/`.

**Dependencies:** E1–E15.

**Acceptance criteria:** Every type completes the full lifecycle; no student-visible change happens before approval; every action writes an audit row; the matrix is green.

**Tests:** `AdminSurfaceMatrixTests` parameterised over all ten types and every admin action.

**Phase E gate:** every content type can complete the full lifecycle; nothing is student-visible before approval; every admin and review action is audited.

---

### Phase D — AI features, part 2

#### D4 · AI code review retrieval

**Status:** [x] Done

**What to do:** Store AI feedback for correct submissions and expose it through C2 as `pending`, `available`, or `unavailable`.

**Files to change:** `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackWorker.cs`; `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `SubmissionReviewDto.cs`.

**Dependencies:** C2, B4, A9.

**Acceptance criteria:** Feedback is stored only for correct submissions; C2 transitions from pending to available; an AI failure yields unavailable without failing the request; no feedback exists for wrong submissions.

**Tests:** `CodeReviewTests.EndToEnd_WithFakeAi`; `.PendingToAvailable`; `.Failure_Unavailable`; `.WrongSubmission_NoFeedback`.

---

#### D5 · AI question generator hardening

**Status:** [x] Done

**What to do:** Make generated questions become **pending revisions with `content_id = NULL`** and never publish directly. Reviewer approval creates the question and its options through the E11 pipeline.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.WebApi/Controllers/ReviewController.cs`; `ContentTypeRegistry`; `RevisionDtos.cs`.

**Dependencies:** E11a, A8, A9.

**Acceptance criteria:** Generation creates drafts only; no live question exists before approval; approval creates exactly one question with its options; an invalid AI payload is rejected.

**Tests:** `QuestionGenerationTests.CreatesDraftsOnly`; `.NoLiveQuestionBeforeApproval`; `.ApprovalCreatesQuestionAndOptions`; `.InvalidPayload_IsRejected`.

---

#### D6 · Step-by-step solver

**Status:** [x] Done

**What to do:** Expose the step-by-step solver as a tutor mode rather than a new endpoint. The lesson summary is fully covered by C3.

**Files to change:** `src/CodeBac.WebApi/Controllers/AiController.cs`; `TutorDtos.cs`.

**Dependencies:** D2.

**Acceptance criteria:** Solver mode returns a Socratic answer; a full solution is not revealed before an attempt.

**Tests:** `SolverTests.SocraticAnswer`; `.NoFullSolutionBeforeAttempt`.

---

### Phase F — NFR, security, and resilience

#### F1 · HTTP resilience for AI and runner

**Status:** [x] Done

**What to do:** Add bounded retry, configured timeouts, and a circuit breaker for AI and runner calls.

- Retry once with a bounded delay.
- Use configured timeouts for AI and runner.
- Map failures to `503 AI_UNAVAILABLE` or `503 RUNNER_UNAVAILABLE`.
- A failing runner must **not** consume an exercise attempt.

**Files to change:** `src/CodeBac.WebApi/Program.cs` / `ServiceCollectionExtensions.cs` (`Microsoft.Extensions.Http.Resilience`); `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`, `CodeRunnerClient.cs`.

**Dependencies:** A3, A9.

**Acceptance criteria:** Runner failure returns 503 and consumes no attempt; AI timeout falls back or returns 503 per endpoint policy; the circuit opens after repeated failures; retries are bounded.

**Tests:** `ResilienceTests.RunnerFailure_Returns503_NoAttemptConsumed`; `.AiTimeout_FallsBackOr503`; `.CircuitOpens`; `.RetryIsBounded`.

---

#### F2 · Rate limiting

**Status:** [x] Done

**What to do:** Add the AI rate-limit policy on `/ai/*`, keep the auth and code-execution policies, and return `Retry-After` with 429.

**Files to change:** `src/CodeBac.WebApi/Program.cs`; rate-limiter configuration in `ServiceCollectionExtensions.cs`; `appsettings.json`.

**Dependencies:** A3.

**Acceptance criteria:** The threshold is enforced; `Retry-After` is present; per-role or per-user keys are used where required; existing policies still work.

**Tests:** `RateLimitTests.Threshold`; `.RetryAfterHeader`; `.PerRoleKey`.

---

#### F3 · Security hardening

**Status:** [x] Done

**What to do:** Close the security gaps required by the NFRs.

- Validate a JWT key of at least 256 bits at startup.
- Set refresh-cookie flags correctly.
- Keep refresh-token reuse detection from A4.
- Verify PBKDF2/HMAC settings.
- Send no PII to AI or runner.
- Run a dependency/CVE scan and record sandbox no-egress evidence.

**Files to change:** `src/CodeBac.WebApi/Program.cs`; JWT and Identity options; `src/CodeBac.WebApi/Extensions/ServiceCollectionExtensions.cs`; `Dockerfile`; `runner/README.md`; security scan configuration.

**Dependencies:** A4, A7.

**Acceptance criteria:** A weak key fails startup; cookie flags are correct; no PII appears in outbound fake requests; the CVE scan and sandbox evidence are recorded.

**Tests:** `SecurityTests.WeakKey_FailsStartup`; `.CookieFlags`; `.NoPiiInOutboundRequests`; CVE scan artifact.

---

#### F4 · Reliability

**Status:** [x] Done

**What to do:** Ensure multi-table operations use one transaction and the isolation level required by §6.3 (or a documented advisory-lock equivalent).

**Files to change:** controllers and services that write multiple tables (`ExercisesController`, `QuizzesController`, `ReviewController`); `src/CodeBac.Infrastructure/Persistence/CodeBacDbContext.cs`.

**Dependencies:** B2, B3, E15.

**Acceptance criteria:** An injected failure rolls back all tables; concurrent operations preserve invariants; no partial rows remain.

**Tests:** `ReliabilityTests.InjectedFailure_RollsBackAll`; `.ConcurrentOperations_PreserveInvariants`.

---

#### F5 · Performance

**Status:** [x] Done

**What to do:** Review indexes for all list and filter paths, measure read and transactional latency against the spec targets, and update the load profile.

**Files to change:** entity configurations/indexes; `tests/load`; `tests/load/RESULTS.md`.

**Dependencies:** C1–C15, F1.

**Acceptance criteria:** Read and transactional latency meet the §NFR targets; the load profile covers the new endpoints; results are recorded as evidence.

**Tests:** `LoadProfileTests`; recorded results in `RESULTS.md`.

---

#### F6 · Observability

**Status:** [x] Done

**What to do:** Emit the correlation id on every response and outbound call, and add structured logs for auth, points, attempts, and admin actions.

**Files to change:** `src/CodeBac.WebApi/Middleware/CorrelationIdMiddleware.cs`; logging configuration in `Program.cs`; `AuthController.cs`, points services, `ExercisesController.cs`, `ReviewController.cs`.

**Dependencies:** A6, F1.

**Acceptance criteria:** Log fields are present; correlation propagates to AI and runner calls; no secrets or PII are logged.

**Tests:** `ObservabilityTests.LogFields`; `.CorrelationPropagation`; `.NoSecretsLogged`.

**Phase F gate:** resilience, rate limiting, and security checks pass; latency and observability evidence is recorded.

---

### Phase G — CI, concurrency, and coverage

#### G2 · Concurrency suite

**Status:** [x] Done

**What to do:** Extend `ConcurrencyRaceTests` to cover quiz retry and double submit, the hint cap, idempotency keys, lesson completion points, admin double approval, and refresh-token reuse.

**Files to change:** `tests/CodeBac.IntegrationTests/ConcurrencyRaceTests.cs`; shared test helpers.

**Dependencies:** B2, B3, B5, A7, E15.

**Acceptance criteria:** Every race produces one side effect and no partial rows; failures are deterministic and reproduce locally.

**Tests:** the extended `ConcurrencyRaceTests`.

---

#### G3 · Coverage-gap closure

**Status:** [x] Done

**What to do:** Measure line and branch coverage on Domain and Application logic and add the missing unit tests: score policy, points calculator, streak transitions, weak-topic threshold, attempt limits, lesson gating, and badge thresholds.

**Files to change:** `tests/CodeBac.Domain.Tests/`; `tests/CodeBac.IntegrationTests/` where a unit test is not possible; coverage configuration.

**Dependencies:** A1–E16.

**Acceptance criteria:** At least 80% of core business logic is covered; every calculator and policy has a unit test.

**Tests:** `CoverageReport`; the added unit tests.

---

#### G4 · OpenAPI and traceability sync

**Status:** [x] Done

**What to do:** Regenerate `artifacts/openapi.json`, update the §15/§26 mapping and this plan's status, and contract-test the generated document against the endpoint matrix.

**Files to change:** `artifacts/openapi.json`; `docs/` traceability document; `tests/CodeBac.IntegrationTests/OpenApiContractTests.cs`.

**Dependencies:** C1–C15, E16.

**Acceptance criteria:** The generated document contains every endpoint and status code; the drift check passes; the traceability matrix is current.

**Tests:** `OpenApiContractTests.MatchesEndpointMatrix`; `.NoUndeclaredStatusCodes`.

---

#### G5 · Load profile and evidence

**Status:** [x] Done (2026-12-25)

**What to do:** Update the load profile for the new endpoints and record baseline latency evidence.

**Files to change:** `tests/load`; `tests/load/RESULTS.md`; CI artifact upload.

**Dependencies:** F5.

**Acceptance criteria:** The profile covers the student, parent, and admin journeys; results are recorded and reproducible.

**Tests:** the load scripts; recorded results.

**Phase G gate:** CI is green on a clean clone; the concurrency suite is green; coverage meets the core-logic target; OpenAPI drift is enforced.

---

### Phase H — Deployment and operations

#### H2 · Textbook references support

**Status:** [x] Done (2026-12-25)

**What to do:** Expose the `textbook_reference`, `estimated_duration`, and `difficulty` columns added in A2a through the relevant read DTOs. The content team fills the data.

**Files to change:** `LessonDetailDto.cs`, `LessonSummaryDto.cs`, `QuestionDto.cs`, `ExerciseDetailDto.cs`; projections in `LessonsController.cs`, `ExercisesController.cs`, `QuizzesController.cs`.

**Dependencies:** A2a.

**Acceptance criteria:** The fields round-trip through the API; missing values are omitted or null, not invented; the seed still passes.

**Tests:** `TextbookReferenceTests.RoundTrip`; `.MissingValue_IsNull`.

---

#### H3 · Render deployment

**Status:** [~] In progress — Render blueprint (`render.yaml`), opt-in `Database:AutoMigrate`, container `HEALTHCHECK`s, `DEPLOYMENT.md`, smoke scripts (`scripts/smoke-test-deploy.{sh,ps1}`), and Production Docker parity verified locally (2026-12-25); awaiting live Render dashboard deploy.

**What to do:** Deploy the API and runner to Render in Frankfurt, configure secrets, set CORS for the Vercel frontend, and add health checks.

**Files to change:** `render.yaml`; `Dockerfile`; `src/CodeBac.WebApi/appsettings.json`; `DEPLOYMENT.md`.

**Dependencies:** F1, F3, G1.

**Acceptance criteria:** The API and runner are healthy; migrations apply on deploy; CORS allows the frontend origin; secrets are not committed.

**Tests:** deployment smoke test: health, register, login, one lesson read, one code run.

---

#### H6 · Schema artifact

**Status:** [x] Done (2026-12-25)

**What to do:** Regenerate `artifacts/codebac_final_schema.sql` from the final migration history and verify it matches a clean database.

**Files to change:** `artifacts/codebac_final_schema.sql`; the generation script; `DEPLOYMENT.md`.

**Dependencies:** A1–E16.

**Acceptance criteria:** The artifact matches a clean database; the diff check is documented; no migration drift remains.

**Tests:** `SchemaArtifactTests.MatchesCleanDatabase`.

---

#### H4 · Post-deployment load and pilot verification

**Status:** [ ] Not started

**What to do:** Run the load profile against the deployed API and record pilot verification results.

**Files to change:** `tests/load`; `RESULTS.md`; `DEPLOYMENT.md`.

**Dependencies:** H3, G5.

**Acceptance criteria:** The deployed API meets the spec latency targets; the pilot journey passes; results are recorded.

**Tests:** post-deployment load run; pilot checklist.

**Phase H gate:** API and runner healthy; migrations applied; demo database isolated; schema artifact current; load and pilot evidence recorded.

---

## 7. Endpoint completion matrix (§15.5)

Legend: ✅ implemented · ⚠️ renamed or partial · ❌ missing · **Task** = plan item · **Deferred** = excluded from this plan.

| Module | Endpoint | Status | Task |
|---|---|---|---|
| Auth | `POST /auth/register/student` | ✅ | A4 |
| Auth | `POST /auth/register/parent` | ✅ | A4 |
| Auth | `POST /auth/verify-email` | ✅ (plus GET `/confirm-email` alias) | A4 |
| Auth | `POST /auth/resend-verification` | ✅ (plus `/resend-confirmation` alias) | A4 |
| Auth | `POST /auth/login` | ✅ | A4 |
| Auth | `POST /auth/refresh` | ✅ | — |
| Auth | `POST /auth/logout` | ✅ | — |
| Auth | `POST /auth/forgot-password` | ✅ | — |
| Auth | `POST /auth/reset-password` | ✅ | — |
| Auth | `POST /auth/change-password` | ✅ | A4 |
| Auth | `GET /auth/google` | ❌ | **Deferred `DEF-1`** |
| Users | `GET /users/me` | ✅ | A5 |
| Users | `GET /users/me/dashboard` | ✅ | — |
| Users | `PUT /users/profile` | ✅ | A5 |
| Users | `GET /users/me/linking-code` | ✅ (plus `POST .../regenerate`) | B7 |
| Users | `DELETE /users/me` | ✅ | — |
| Curriculum | `GET /subjects` | ✅ | — |
| Curriculum | `GET /subjects/{id}/units` | ✅ | — |
| Lessons | `GET /lessons/{id}` | ✅ | — |
| Lessons | `PATCH /lessons/{id}/progress` | ✅ | B2 |
| Lessons | `GET /lessons/{id}/summary` | ✅ | C3 |
| Glossary | `GET /glossary?search=&lessonId=` | ✅ | C4 |
| Glossary | `GET /glossary/{id}` | ✅ | C4 |
| Exercises | `GET /exercises/{id}` | ✅ | B1, B5 |
| Code | `POST /code/run` | ✅ | F1 |
| Code | `GET /code/languages` | ✅ | A6 |
| Exercises | `POST /exercises/{id}/submit` | ✅ | B1, B2 |
| Exercises | `GET /exercises/{id}/submissions` | ✅ (plus `.../{submissionId}`) | C1 |
| Exercises | `POST /exercises/{id}/hints` | ✅ | B5 |
| Exercises | `GET /exercises/{id}/solution` | ✅ | B1 |
| Quizzes | `GET /quizzes?lessonId=&unitId=` | ✅ | C5 |
| Quizzes | `GET /quizzes/{id}` | ✅ | — |
| Quizzes | `POST /quizzes/{id}/attempts` | ✅ (plus `/start` alias) | C5 |
| Quizzes | `PUT .../attempts/{id}/answers` | ✅ | C6 |
| Quizzes | `POST .../attempts/{id}/submit` | ✅ | B3 |
| Quizzes | `GET .../attempts/{id}` | ✅ | — |
| Mock exams | `GET /mock-exams` | ✅ | — |
| Mock exams | `GET /mock-exams/{id}` | ✅ | C7 |
| Mock exams | `POST /mock-exams/{id}/attempts` | ✅ (plus `/start` alias) | C7 |
| Mock exams | `POST .../attempts/{id}/submit` | ✅ | B3 |
| Mock exams | `GET .../attempts/{id}` | ✅ | — |
| Progress | `GET /progress/overview` | ✅ (plus `/summary` alias) | C14 |
| Progress | `GET /progress/weak-topics` | ✅ | B3, D1 |
| Progress | `GET /recommendations` | ✅ | C9, D1 |
| AI | `POST /ai/tutor` | ✅ (tutor + solver modes) | D2, D6 |
| AI | `GET /ai/tutor/history` | ✅ | C8 |
| AI | `GET .../submissions/{id}/review` | ✅ | C2, D4 |
| Gamification | `GET /gamification/me` | ✅ | C10 |
| Gamification | `GET /gamification/points-history` | ✅ (plus `/points` alias) | C10 |
| Gamification | `GET /gamification/badges` | ✅ | — |
| Gamification | `GET /gamification/leaderboard?board=` | ✅ (`?type=alltime\|weekly`, with caller rank) | B8, C10 |
| Community | `GET /community/posts` | ✅ | — |
| Community | `POST /community/posts` | ✅ | — |
| Community | `GET /community/posts/{id}` | ✅ | C11 |
| Community | `POST /community/posts/{id}/answers` | ✅ | — |
| Community | `PATCH /community/answers/{id}/best` | ✅ | F4 |
| Community | `DELETE /admin/community/posts/{id}` | ✅ | E13 |
| Community | `DELETE /community/answers/{id}` | ✅ | C12 |
| Parent | `GET /parent/students` | ✅ (plus `POST /parent/link`) | B7 |
| Parent | `GET /parent/students/{id}/dashboard` | ✅ (plus `.../progress` alias) | C15 |
| Admin | `GET /admin/users` | ✅ (with role & search filters) | A6, E14 |
| Admin | `POST /admin/users/{id}/suspend`, `.../ban`, `.../reactivate` | ✅ (plus `PATCH .../status` alias) | E14 |
| Admin | `POST /admin/users/{id}/promote-reviewer` | ✅ | E14 |
| Admin | `POST /admin/reviewers` | ✅ | E14 |
| Admin | `GET /admin/content/{type}` | ✅ | E5 |
| Admin | `POST /admin/content/{type}` | ✅ | E6 |
| Admin | `PUT /admin/content/{type}/{id}` | ✅ | E7 |
| Admin | `POST /admin/revisions/{id}/submit` | ✅ | E10 |
| Admin | `PUT /admin/revisions/{id}` | ✅ | E12 |
| Admin | `DELETE /admin/content/{type}/{id}` | ✅ | E8 |
| Admin | `POST /admin/content/{type}/{id}/restore` | ✅ | E9 |
| Admin | `GET /admin/audit-log` | ✅ | E13 |
| Admin | `POST /admin/ai/generate-questions` | ✅ | D5, E11a |
| Review | `GET /review/revisions?status=pending` | ✅ | E11 |
| Review | `GET /review/revisions/{id}` | ✅ (with diff) | E11a, E11b |
| Review | `POST /review/revisions/{id}/approve` | ✅ (all 10 content types) | E11a, E11b |
| Review | `POST /review/revisions/{id}/request-changes` | ✅ (plus `/reject` alias) | E12 |
| Search | `GET /search?q=` (FR-SRCH-001) | ✅ | C13 |

**Cross-cutting rules:** ownership mismatch returns 404; unpublished or soft-deleted content returns `CONTENT_NOT_PUBLISHED` or 404; pagination caps come from A6; the correlation header is always present; route aliases keep old paths working; synchronized artifact at `artifacts/openapi.json` and `artifacts/traceability-matrix.md`.

---

## 8. Requirements traceability matrix

Status: **Done** · **Partial** · **Missing** · **FE** (frontend-owned) · **N/A** (external service) · **Deferred**.

### 8.1 Functional requirements

| ID | Requirement | Status | Task(s) |
|---|---|---|---|
| FR-AUTH-001 | Student/parent registration | Done | A4 |
| FR-AUTH-002 | Auth and session establishment | Done | A4 |
| FR-AUTH-003 | Logout and session revocation | Done | — |
| FR-AUTH-004 | Profile management (leaderboard default true) | Done | A4, A5, B8 |
| FR-AUTH-005 | Role identification and RBAC | Done | A5, G2 |
| FR-AUTH-006 | Password reset & change | Done | A4 |
| FR-CURR-001 | Curriculum structure | Done | — |
| FR-CURR-002 | Lesson navigation | Done | — |
| FR-CURR-003 | Progress visualization | Done | — |
| FR-CURR-004 | Textbook and syllabus alignment | Partial (schema done; DTOs in H2) | A2a (Done), H2 |
| FR-LESS-001 | Multimodal lesson content | Partial (FE render; backend API Done) | C3 |
| FR-LESS-002 | Video embeds | Done | — |
| FR-LESS-003 | Lesson progress tracking | Done | — |
| FR-LESS-004 | Manual completion and 10 points | Done | B9 |
| FR-LESS-005 | Exercise-gated completion (Solved or Attempted) | Done | B1, B2 |
| FR-GLOS-001 | In-lesson glossary | Done | — |
| FR-GLOS-002 | Bilingual definitions | Done | — |
| FR-GLOS-003 | Searchable glossary | Done | C4 |
| FR-CODE-001 | In-browser editor | FE | — |
| FR-CODE-002 | Starter code and reset | Partial (FE reset; backend starter Done) | — |
| FR-CODE-003 | Code execution and output | Done | F1 |
| FR-CODE-004 | Multi-language extensibility | Done | A6, F5 |
| FR-EXER-001 | Problem and specification display | Done | B1 |
| FR-EXER-002 | Automated test evaluation | Done | — |
| FR-EXER-003 | Five-submission and status behaviour | Done | B1 |
| FR-EXER-004 | Solution unlock | Done | B1, D6 |
| FR-EXER-005 | Two progressive hints | Done | B5 |
| FR-EXER-006 | Exercise points | Done | B9 |
| FR-ASMT-001 | Post-lesson quizzes | Done | C5, C6 |
| FR-ASMT-002 | Timed mock exams | Done | B6, C7 |
| FR-ASMT-003 | Three-attempt quota | Done | — |
| FR-ASMT-004 | Score policy | Done | B3 |
| FR-ASMT-005 | Assessment points (5 per correct, once) | Done | B3, B9 |
| FR-ASMT-006 | Diagnostic explanations | Done | — |
| FR-ASMT-007 | Weak-topic computation | Done | B3, D1 |
| FR-PROG-001 | Progress aggregation | Done | C14 |
| FR-PROG-002 | Analytics dashboard | Done | C10, C14 |
| FR-AI-001 | Socratic tutor | Done | D2, D6 |
| FR-AI-002 | Source citations | Done | D2 |
| FR-AI-003 | Adaptive explanations | Done | D2 |
| FR-AI-004 | AI code review | Done | B4, C2, D4 |
| FR-AI-005 | Learning recommendations | Done (backend-computed via `WeakTopicService`) | C9, D1 |
| FR-AI-006 | AI question generator | Done | D5, E11a |
| FR-GAME-001 | Points ledger | Done | B9 |
| FR-GAME-002 | Badge progression | Done | G3 |
| FR-GAME-003 | Cairo streak | Done | G3 |
| FR-GAME-004 | Dual leaderboards (opt-out) | Done | B8, C10 |
| FR-COMM-001 | Lesson Q&A | Done | C11 |
| FR-COMM-002 | Best answer | Done | F4 |
| FR-COMM-003 | Admin moderation | Done | C12, E13 |
| FR-COMM-004 | Inter-school challenges | Deferred (`DEF-3`) | — |
| FR-PRNT-001 | Parent linking | Done | B7 |
| FR-PRNT-002 | Read-only parent portal | Done | C15 |
| FR-SRCH-001 | Unified search | Done | C13 |

### 8.2 Non-functional requirements

| ID | Requirement | Status | Task(s) |
|---|---|---|---|
| NFR-USAB-001 | Beginner-friendly UX | FE | — |
| NFR-PERF-001 | Page load target | FE | — |
| NFR-PERF-002 | API latency target | Partial (local baseline Done; Render post-deploy in H4) | F5 (Done), G5, H4 |
| NFR-PERF-003 | AI latency target and fallback | Done | F1, D2 |
| NFR-RELI-001 | Data and progress integrity | Done | F4, G2 |
| NFR-RELI-002 | Fault-tolerant degradation | Done | F1 |
| NFR-SECU-001 | Cryptographic auth | Done | F3 |
| NFR-SECU-002 | RBAC and isolation | Done | A5, E16, G2 |
| NFR-SECU-003 | Minor privacy and minimization | Done | A4, F6 |
| NFR-SECU-004 | Sandbox security | Done | F3 |
| NFR-SECU-005 | AI prompt-injection defense | N/A (AI service) | A9 contract |
| NFR-SCAL-001 | Stateless scaling | Done | — |
| NFR-MAINT-001 | Modularity and versioning | Done | A–G |
| NFR-ACCS-001 | RTL Arabic | FE | — |
| NFR-ACCS-002 | WCAG 2.1 AA | FE | — |

---

## 9. Database and migration plan

Order matters. Do not add new migrations before A1.

1. **A1** — consolidate migration history; one snapshot.
2. **A2a, A2b, A2c** — `AddSpecColumns`, `AddSoftDelete`, `AlignResourceAndRevisionColumns`: lesson `textbook_reference` and `estimated_duration`, exercise `difficulty`, question `textbook_reference`, resource `caption → title`, soft-delete `deleted_at` and `deleted_by`, content revision column renames plus `revision_number`, and indexes.
3. **A8** — `MakeContentRevisionContentIdNullable`: `content_id uuid NULL`, backfill `Guid.Empty → NULL`.
4. **A7** — `AddIdempotencyKeys`: request-key table and unique `(scope, key)`.
5. **B5** — `AddHintConsumptions`: table plus partial unique index.
6. **B3** — `AddQuizCountedScore` only if the counted score is not already stored. Reconcile the existing dirty quiz migration instead of duplicating it.
7. **B8** — `FixLeaderboardDefault`: database default `true`; no forced flip of existing opt-outs.
8. **B7** — `AddParentLinkingRevocation`: nullable `expires_at` and `revoked_at`, partial unique index on active codes, **no expiry backfill**.
9. **E11c** — `AddContentReindexQueue`: dedicated queue table for the re-index marker.
10. Every migration: `dotnet ef migrations add`, review the generated SQL, run `dotnet ef database update` on a clean database, and add a schema assertion.
11. **H6** — regenerate `artifacts/codebac_final_schema.sql` from the final history.

**Migration hygiene rules:**

- One migration per logical change; do not mix renames, data, and index changes where a failure would be ambiguous.
- Always include a down/rollback path or document why it is irreversible.
- Never edit an applied migration; add a new one.
- Keep `content_id` nullable with no foreign key, exactly as §14 specifies.

---

## 10. Test strategy and quality gates

### 10.1 Test ownership by phase

| Phase | Tests shipped with the phase |
|---|---|
| A | migration and schema, RFC 7807, auth, profile and RBAC, pagination and correlation, idempotency, nullable revision, AI contract and fake |
| B | exercise states, lesson gating, quiz policy and points, AI-review trigger, hints, expiry, parent linking, leaderboard default, points invariants |
| C | one success, one auth or ownership, and one not-found or validation test per endpoint |
| D | recommendations, tutor depth, hint integration, code-review retrieval, question generation, summary and solver |
| E | per-type lifecycle, validation, publish gating, restore, audit, diff, request-changes, double approval |
| F | resilience, rate limit, security startup checks, rollback, load, logging |
| G | CI execution, concurrency suite, coverage gaps, OpenAPI drift, load evidence |
| H | deployment smoke, schema artifact, post-deployment load |

### 10.2 Gates

| Gate | Criteria |
|---|---|
| Build | 0 warnings / 0 errors |
| Unit | At least 80% of core business logic; every calculator covered |
| Integration | Critical flows: register → verify → login, submit → solve → lesson complete, quiz and exam policy, admin lifecycle, restore |
| Contract | 100% §15 endpoint coverage; RFC 7807; only declared status codes |
| RBAC | 100% negative matrix pass; ownership 404s |
| Concurrency | No double points, attempts, or hints; admin double approval rejected; quiz retries safe |
| Performance | Meets the spec read and transactional latency targets |
| Security | Zero high or critical CVEs; sandbox no-egress evidence |
| Docs | OpenAPI and §15/§26 synchronized; this plan updated |

### 10.3 Test layout

- `tests/CodeBac.Domain.Tests` — existing; add pure unit tests for calculators and services.
- `tests/CodeBac.IntegrationTests` — extend per controller using `TestWebApplicationFactory` and `X-Test-User-Id` / `X-Test-Role`.
- `tests/CodeBac.IntegrationTests/Fakes/FakeAiService.cs` — deterministic AI server from A9.
- `tests/load` — load profile updated for the new endpoints.
- `.github/workflows/ci.yml` — build, tests, and OpenAPI drift.

---

## 11. Risks and dependencies

| Risk | Impact | Mitigation |
|---|---|---|
| Admin pipeline is broad and cross-type | incomplete governance surface | E1 registry first; build the lesson vertical slice; add descriptors in batches; E16 cross-type matrix |
| AI team endpoints may be missing | AI features blocked | A9 contract, fake server, deterministic fallbacks; never block C, D, or E |
| Quiz point reinterpretation breaks the ledger | data correctness | R2 rule, per-question dedup keys, retry and concurrency tests, documented no-clawback rule |
| Lesson completion rule misread | wrong progression and points | B2 scoring matrix and tests; `Attempted` unlocks, only `Solved` earns |
| Leaderboard default conflict (§9.8 against FR-AUTH-004) | wrong default behaviour | R1: participate by default, opt out; B8 tests; correct the spec text |
| Parent code expiry conflict (§9.9 against the old decision record) | security or UX mismatch | C3: no expiry; nullable `expires_at`; B7 tests |
| Nullable `content_id` migration on existing rows | data loss | Backfill `Guid.Empty → NULL`; test on a copy; approval create-on-null tested |
| Dirty working tree and split migration folders | broken history | A1 first; one snapshot; clean-database test |
| Admin double approval | duplicate content | E15 advisory lock and one transaction; G2 race test |
| Free-tier cold starts | latency target missed | health pinger, Frankfurt deployment, post-deployment load evidence |
| Test database pollution | demo risk | isolated `CODEBAC_TEST_CONNECTION`; CI service; H5 hygiene |

**External dependencies:**

- AI Service team (`codebac-ai`) provides the RAG Tutor (`POST /tutor/ask`, `GET /lessons`) and any remaining `/internal/*` endpoints against the A9 contract (excluding recommendations).
- Content team supplies Secondary 1 textbook metadata and, separately, Secondary 2 content.
- Frontend consumes the contracts; frontend rendering is not part of this plan.

---

## 12. Scope boundaries and deferred items

### 12.1 Deferred from this plan

#### DEF-1 · Google OAuth

`GET /auth/google` is deferred. No provider configuration, endpoint, or UI flow is added. `AuthResponseDto` stays extensible so the flow can be added later without a breaking change. This is a product deferral, not a technical dependency.

#### DEF-2 · Secondary 2 curriculum content

All Secondary 2 content is deferred. The MVP is Secondary 1 only. Do not add Secondary 2 seeds, tests, or migrations in this plan. Content authoring belongs to the content team.

#### DEF-3 · Inter-school challenges

Inter-school challenges are specified for a later phase and are deferred. No backend work is included here.

### 12.2 Out of scope (owned elsewhere)

- React frontend implementation, rendering, and accessibility remediation.
- FastAPI AI model quality, fine-tuning, and RAG indexing quality; the backend owns only the contract and fallbacks.
- Code Runner engine choice; the contract and service already exist.
- Mobile apps and teacher portal, which the spec excludes.

---

## 13. Definition of done

Full V4 backend is done when all of the following are true:

- One migration history and one model snapshot; a clean database deploys from scratch; §14 columns, constraints, and soft-delete fields exist.
- Every §15.5 endpoint exists with the specified method, role, request/response shape, and status codes, or a documented approved alias.
- Every §9 business rule is enforced and tested, including the B2 lesson matrix, quiz policy, hints, expiry, parent linking, leaderboard default, and points invariants.
- The admin content lifecycle works for all ten content types: create, update, submit, diff, request changes, resubmit, approve, soft delete, restore, and audit.
- New content approves from `content_id = NULL` and creates exactly one entity; updates do not duplicate.
- The AI contract is fixed; tutor (via `codebac-ai` RAG Tutor), hints, code review, question generation, and lesson summary work with fakes and deterministic fallbacks, while personalization and recommendations run purely on backend calculations.
- Resilience, rate limiting, security hardening, reliability, performance, and observability meet their NFR targets.
- CI is green on a clean clone; the concurrency suite passes; core business logic coverage is at least 80%.
- OpenAPI, the schema artifact, and the traceability matrix are current.
- The deployed API and runner are healthy; load and pilot evidence is recorded.
- Google OAuth, Secondary 2 content, and inter-school challenges remain deferred and are not falsely marked complete.

---

## 14. Master task checklist

Execution tasks are listed first; deferred items follow at the end.

- [x] **A1** — Consolidate migration history
- [x] **G1** — CI workflow
- [ ] **H5** — Demo database hygiene *(code, isolation tests, and reset docs complete; pending manual Neon password rotation)*
- [x] **A2a** — Spec columns and indexes
- [x] **A2b** — Soft delete
- [x] **A2c** — Resource and revision column alignment
- [x] **A3** — RFC 7807 error contract
- [x] **A4** — Auth contract and missing flows
- [x] **A5** — Profile access for all roles and leaderboard preference
- [x] **A6** — API conventions pass
- [x] **A7** — Idempotency keys for write paths
- [x] **A8** — Content revision identity: nullable `content_id`
- [x] **A9** — AI service contract and mock (RAG Tutor & proxies)
- [x] **B1** — Exercise terminal states and `Attempted`
- [x] **B2** — Lesson completion per §9.1
- [x] **B3** — Quiz score policy and points
- [x] **B4** — AI review trigger only on correct submission
- [x] **B5** — Progressive hints: AI, authored fallback, maximum 2
- [x] **B6** — Attempt expiry consistency
- [x] **B7** — Parent linking rules
- [x] **B8** — Leaderboard default: participate, opt out
- [x] **B9** — Points invariants audit
- [x] **C1** — Submission history
- [x] **C2** — Submission review state
- [x] **C3** — Lesson summary
- [x] **C4** — Glossary detail and search
- [x] **C5** — Quiz list and quota
- [x] **C6** — Save quiz answers
- [x] **C7** — Mock exam detail
- [x] **D1** — Recommendation pipeline (backend calculations only)
- [x] **D2** — Tutor contract depth
- [x] **C8** — Tutor history
- [x] **C9** — Recommendations endpoint
- [x] **C10** — Gamification dashboard
- [x] **C11** — Community post detail
- [x] **C12** — Community answer moderation
- [x] **C13** — Unified search
- [x] **C14** — Progress overview
- [x] **C15** — Parent dashboard alias
- [x] **E1** — Content type registry and lesson descriptor
- [x] **E2** — Descriptors: subjects, units, glossary
- [x] **E3** — Descriptors: resources, summaries, questions
- [x] **E4** — Descriptors: exercises, quizzes, mock exams
- [x] **E5** — Admin content read
- [x] **E6** — Admin content create
- [x] **E7** — Admin content update
- [x] **E8** — Admin content soft delete
- [x] **E9** — Admin content restore
- [x] **E10** — Revision numbering and submit
- [x] **E11a** — Approval for all content types
- [x] **E11b** — Revision diff
- [x] **E11c** — Re-index marker
- [x] **E12** — Request-changes and resubmit
- [x] **E13** — Audit log read
- [x] **E14** — Reviewer administration
- [x] **E15** — Admin transactionality and concurrency
- [x] **E16** — Admin surface regression matrix
- [x] **D4** — AI code review retrieval
- [x] **D5** — AI question generator hardening
- [x] **D6** — Step-by-step solver
- [x] **F1** — HTTP resilience for AI and runner
- [x] **F2** — Rate limiting
- [x] **F3** — Security hardening
- [x] **F4** — Reliability
- [x] **F5** — Performance
- [x] **F6** — Observability
- [x] **G2** — Concurrency suite
- [x] **G3** — Coverage-gap closure
- [x] **G4** — OpenAPI and traceability sync
- [x] **G5** — Load profile and evidence
- [x] **H2** — Textbook references support
- [ ] **H3** — Render deployment
- [x] **H6** — Schema artifact
- [ ] **H4** — Post-deployment load and pilot verification

- [ ] **DEF-1** — Google OAuth (deferred)
- [ ] **DEF-2** — Secondary 2 curriculum content (deferred)
- [ ] **DEF-3** — Inter-school challenges (deferred)
