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
- FastAPI AI Service implementation (`C:\...\CodeBac\codebac-ai`) — the backend ships contracts, fakes, and fallbacks; the AI team implements `/internal/*`.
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
| **R7** | **The AI tutor/recommendations contract is fixed in Phase A with a mock.** | Typed DTOs, `IAiService` methods, and a fake HTTP server in A9; Phase D consumes the contract. The AI team is not on the critical path. |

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
| **C4** | **Content revision schema:** §14 uses `content_type` / `content_data` / `revision_number` / `created_by` / nullable `content_id`; current code uses `entity_type` / `content_snapshot` / `author_id` / non-nullable `entity_id`. | Align columns and CLR mapping in A2 and A8. | Migration `AlignSchemaWithSpecV4`. |
| **C5** | **Quiz point award scope:** §9.5 says points follow the counted attempt; current code awards per-question across attempts. | R2: count only the counted attempt's correct questions; insert-only per-question ledger rows; no clawback. | Document the "once per question, monotonic, no clawback" rule in the ADR; tests in B3. |
| **C6** | **Hint provenance:** §15 says hints call the AI service; §9.4 describes authored progressive hints. | R3 hybrid: AI primary, authored fallback, maximum 2. | Document in the hint ADR; tests in B5 and D3. |
| **C7** | **Google OAuth** is optional and outside the MVP. | Defer. | Keep `AuthResponseDto` extensible; no endpoint. See `DEF-1`. |
| **C8** | **Secondary 2 content** is Phase 2 and does not exist in the seed. | Defer; MVP is S1 only. | Content-team task outside this plan. See `DEF-2`. |

---

## 5. Execution order

The table is the canonical order. Task cards in §6 appear in the same order.

| # | ID | Task | Depends on |
|---:|---|---|---|
| 1 | A1 | Consolidate migration history | — |
| 2 | A2 | Align schema with §14.4 and the content tables | A1 |
| 3 | A3 | RFC 7807 error contract | A1 |
| 4 | A4 | Auth contract and missing flows | A3 |
| 5 | A5 | Profile access for all roles and leaderboard preference | A3, A4 |
| 6 | A6 | API conventions pass | A3 |
| 7 | A7 | Idempotency keys for write paths | A1, A3 |
| 8 | A8 | Content revision identity: nullable `content_id` | A2 |
| 9 | A9 | AI tutor/recommendations contract and mock | A3 |
| 10 | B1 | Exercise terminal states and `Attempted` | A2, A3 |
| 11 | B2 | Lesson completion per §9.1 | B1, A7 |
| 12 | B3 | Quiz score policy and points | A2, A7 |
| 13 | B4 | AI review trigger only on correct submission | B1, A9 |
| 14 | B5 | Progressive hints: AI, authored fallback, maximum 2 | B1, A9 |
| 15 | B6 | Attempt expiry consistency | B3 |
| 16 | B7 | Parent linking rules | A2, A3 |
| 17 | B8 | Leaderboard default: participate, opt out | A5 |
| 18 | B9 | Points invariants audit | B2, B3 |
| 19 | C1 | Submission history | B1, A6 |
| 20 | C2 | Submission review state | C1, B4 |
| 21 | C3 | Lesson summary | A2, B2 |
| 22 | C4 | Glossary detail and search | A2, A6 |
| 23 | C5 | Quiz list and quota | B3, A6 |
| 24 | C6 | Save quiz answers | B3, B6, A7 |
| 25 | C7 | Mock exam detail | A2 |
| 26 | D1 | Recommendation pipeline | A9, B3 |
| 27 | D2 | Tutor contract depth | A9 |
| 28 | D3 | Hint AI integration | B5, A9 |
| 29 | C8 | Tutor history | D2, A6 |
| 30 | C9 | Recommendations endpoint | D1, A6 |
| 31 | C10 | Gamification dashboard | B8, A6 |
| 32 | C11 | Community post detail | A2, A6 |
| 33 | C12 | Community answer moderation | A2, A3 |
| 34 | C13 | Unified search | A2, A6 |
| 35 | C14 | Progress overview | B2, A6 |
| 36 | C15 | Parent dashboard alias | C14, B7 |
| 37 | E1 | Content type registry and lesson descriptor | A2, A8 |
| 38 | E2 | Descriptors: subjects, units, glossary | E1 |
| 39 | E3 | Descriptors: resources, summaries, questions | E1 |
| 40 | E4 | Descriptors: exercises, quizzes, mock exams | E1 |
| 41 | E5 | Admin content read | E1, A6 |
| 42 | E6 | Admin content create | E1, E5, A8 |
| 43 | E7 | Admin content update | E6 |
| 44 | E8 | Admin content soft delete | E7, A2 |
| 45 | E9 | Admin content restore | E8 |
| 46 | E10 | Revision numbering and submit | E6, E7, A8 |
| 47 | E11 | Review pipeline completion for all types | E10, E2, E3, E4 |
| 48 | E12 | Request-changes and resubmit | E11 |
| 49 | E13 | Audit log read | E8, E9, E10, E11, E12 |
| 50 | E14 | Reviewer administration | A4, A5 |
| 51 | E15 | Admin transactionality and concurrency | E11, E12 |
| 52 | E16 | Admin surface regression matrix | E1–E15 |
| 53 | D4 | AI code review retrieval | C2, B4, A9 |
| 54 | D5 | AI question generator hardening | E11, A8, A9 |
| 55 | D6 | Lesson summary and step-by-step solver | C3, D2 |
| 56 | F1 | HTTP resilience for AI and runner | A3, A9 |
| 57 | F2 | Rate limiting | A3 |
| 58 | F3 | Security hardening | A4, A7 |
| 59 | F4 | Reliability | B2, B3, E15 |
| 60 | F5 | Performance | C1–C15, F1 |
| 61 | F6 | Observability | A6, F1 |
| 62 | G1 | CI workflow | A1 |
| 63 | G2 | Concurrency suite | B2, B3, B5, A7, E15 |
| 64 | G3 | Coverage-gap closure | A1–E16 |
| 65 | G4 | OpenAPI and traceability sync | C1–C15, E16 |
| 66 | G5 | Load profile and evidence | F5 |
| 67 | H2 | Textbook references support | A2 |
| 68 | H3 | Render deployment | F1, F3, G1 |
| 69 | H5 | Demo database hygiene | A1 |
| 70 | H6 | Schema artifact | A1–E16 |
| 71 | H4 | Post-deployment load and pilot verification | H3, G5 |

**Why the order looks the way it does:**

- A1–A9 establish the schema, error contract, auth contract, conventions, idempotency, nullable revision identity, and the fixed AI contract.
- B1–B9 enforce the §9 business rules and points invariants before any endpoint exposes them.
- C1–C7 add the student-facing reads and quiz-answer writes that do not depend on the AI recommendation or tutor contracts.
- D1–D3 are placed before C8 and C9 because those endpoints expose recommendation and tutor-history data; D3 follows B5 because it replaces the authored-only hint path with the AI path.
- C8–C15 complete the student and parent read surface.
- E1–E16 complete the admin governance and review pipeline. The whole block precedes D5 because generated questions may only become pending revisions and may only be published by the approval pipeline.
- D4–D6 close the remaining AI features against the completed endpoints and pipeline.
- F1–F6, G1–G5, and H2–H6 harden, verify, and deploy the finished surface. H4 is last because it requires both deployment and the load profile.

---

## 6. Task cards

Each card is one reviewable PR. The card order matches §5.

### Phase A — Foundation and contracts

#### A1 · Consolidate migration history

**Status:** [ ] Not started

**What to do:** Reconcile migration history against the databases that already exist, without losing an applied migration.

1. **Inventory before editing.** For every database in use (local dev, shared dev/staging, demo, and each Neon branch used for testing), read `"__EFMigrationsHistory"` or run `dotnet ef migrations list --connection <conn>`, and record which migration IDs are applied where in `docs/migration-history.md`.
2. **Back up before touching history.** Take a `pg_dump -Fc` of every database that holds data, store the dump outside the repo, and record the exact restore command next to the inventory.
3. Pick `src/CodeBac.Infrastructure/Migrations` as the canonical folder.
4. Reconcile per ID: keep the IDs that are already applied (re-introduce their files with the original IDs if they only exist in the other folder), and resolve the untracked `RemoveMasteryTierFromQuizAttempts` migration against the inventory.
5. Remove stale snapshots/designers so exactly one `CodeBacDbContextModelSnapshot.cs` remains; confirm the migrations assembly in `Program.cs`.
6. Verify: `dotnet ef migrations list` matches the inventory; `has-pending-model-changes` is clean; a clean database deploys; and a **restored copy** of an existing database updates with `dotnet ef database update` without re-running an applied migration.
7. **Rollback path:** document both options — restore the `pg_dump` backup, or `dotnet ef database update <previous-migration>` when the consolidation made no destructive change. Rehearse the restore once on a scratch database.

**Files to change:** `src/CodeBac.Infrastructure/Migrations/`, `src/CodeBac.Infrastructure/Persistence/Migrations/`, `src/CodeBac.Infrastructure/Migrations/CodeBacDbContextModelSnapshot.cs`, `src/CodeBac.WebApi/Program.cs`; new `docs/migration-history.md`.

**Dependencies:** None.

**Acceptance criteria:** The applied-migration inventory is committed; every database with data has a backup and one restore is rehearsed; an existing database keeps its applied history and updates cleanly; a clean database deploys from scratch; exactly one snapshot exists; no pending model changes; the existing test suite passes.

**Tests:** `MigrationHistoryTests.SingleSnapshotExists`; `.CleanDatabase_AppliesAllMigrations` (opt-in via `CODEBAC_TEST_CONNECTION`); `.NoPendingModelChanges`; `.ExistingDatabase_HistoryIsPreserved` (restore a dump, run update, compare `__EFMigrationsHistory`); restore rehearsal recorded in `docs/migration-history.md`.

---

#### G1 · CI workflow

**Status:** [ ] Not started

**What to do:** Add `.github/workflows/ci.yml` with restore, build, unit tests, integration tests against a PostgreSQL service (`CODEBAC_TEST_CONNECTION`), a migration-drift check, an OpenAPI drift check, and artifact upload. It runs from the first possible point so every later PR is gated by it.

**Files to change:** new `.github/workflows/ci.yml`; `tests/CodeBac.IntegrationTests/TestConfiguration.cs` if the connection variable needs adjustment.

**Dependencies:** A1.

**Acceptance criteria:** CI is green on a clean clone; all suites run; a new migration without a regenerated snapshot fails the run; the OpenAPI drift check fails on an uncommitted contract change.

**Tests:** The existing suites run in CI; the workflow itself is the test.

---

#### H5 · Demo database hygiene

**Status:** [ ] Not started

**What to do:** Isolate the demo database from the test database, rotate the Neon password, and document the seed/reset procedure.

- Give demo and integration tests separate connection strings; the test suite refuses to start if it resolves to the demo connection.
- Rotate the Neon password and update the deployment secret.
- Document the reset procedure and rehearse it using the A1 backup: dump, reset, seed, smoke test. Never reset a database without a fresh backup.

**Files to change:** `.env.local` template; `README.md`; `tests/CodeBac.IntegrationTests/TestConfiguration.cs`; deployment notes; `docs/migration-history.md` (backup commands).

**Dependencies:** A1.

**Acceptance criteria:** Tests never touch the demo database; the password is rotated; the reset procedure reproduces the seed from a backup; no reset step runs without a fresh dump.

**Tests:** `DemoDatabaseTests.ConnectionIsIsolated`; `.TestRun_RefusesDemoConnection`; smoke test after reset.

---

#### A2a · Curriculum columns: textbook reference, duration, difficulty

**Status:** [ ] Not started

**What to do:** Add the missing §14 curriculum columns and their indexes. Schema and entity mapping only; exposing them in read DTOs is H2.

- `LESSONS`: add `textbook_reference`, `estimated_duration` (FR-CURR-004).
- `EXERCISES`: add `difficulty`.
- `QUESTIONS`: add `textbook_reference`.
- Add the read-path indexes: `lessons(unit_id, order_index)`, `exercises(lesson_id)`, `questions(lesson_id)`.
- Extend the seed so existing rows get `NULL` (or an explicit default) rather than invented values.

**Files to change:** `src/CodeBac.Domain/Entities/Lesson.cs`, `Exercise.cs`, `Question.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/CurriculumConfiguration.cs`; new migration `*_AddCurriculumMetadataColumns.cs`; `src/CodeBac.Infrastructure/Persistence/Seed/CurriculumSeeder.cs`.

**Dependencies:** A1.

**Acceptance criteria:** The generated SQL adds exactly the four columns and three indexes; the seed still creates 13 units / 39 lessons / 585 questions; EF round-trips all four columns; no build warnings.

**Tests:** `SchemaTests.SpecColumnsExist_Curriculum` (reads `information_schema`); `SchemaTests.ReadPathIndexesExist`; `CurriculumSeederTests.Seed_StillPasses_AfterAlignment`; `CurriculumMetadataTests.RoundTrip`.

---

#### A2b · Soft-delete infrastructure

**Status:** [ ] Not started

**What to do:** Add soft delete to every soft-deletable content table and make student queries exclude deleted rows by default.

- Add `deleted_at`, `deleted_by` (both nullable) and implement `ISoftDeletable` on lessons, exercises, questions, glossary terms, learning resources, summaries, community posts, and community answers.
- Apply global query filters that exclude `deleted_at IS NOT NULL`; admin and restore paths use `IgnoreQueryFilters()` explicitly.
- Deletion is always a timestamp write; no hard delete and no cascade delete of children.
- Backfill is unnecessary: existing rows stay `NULL`.

**Files to change:** `src/CodeBac.Domain/Common/ISoftDeletable.cs`, `BaseEntity.cs`; the eight entity classes; `src/CodeBac.Infrastructure/Persistence/Configurations/CurriculumConfiguration.cs`, `GlossaryConfiguration.cs`, `CommunityConfiguration.cs`, `GovernanceConfiguration.cs`; `CodeBacDbContext.cs`; new migration `*_AddSoftDelete.cs`.

**Dependencies:** A2a.

**Acceptance criteria:** Student-facing queries never return a soft-deleted row; admin queries can still read them; `DELETE` writes timestamps only; the migration is additive and reversible.

**Tests:** `SoftDeleteTests.StudentQueriesExcludeDeletedRows`; `.AdminCanSeeDeletedRows`; `.DeleteWritesTimestampsOnly`; `.MigrationIsAdditive`.

---

#### A2c · Content revision column alignment and resource title rename

**Status:** [ ] Not started

**What to do:** Align `CONTENT_REVISIONS` and `LEARNING_RESOURCES` with §14, preserving existing data.

- `CONTENT_REVISIONS`: map `EntityType` → `content_type`, `ContentSnapshot` → `content_data`, `AuthorId` → `created_by`; add `revision_number` (backfilled to `1` for existing rows) with a unique index on `(content_type, content_id, revision_number)`.
- Leave `content_id` non-nullable here; A8 makes it nullable.
- `LEARNING_RESOURCES`: rename `caption` → `title` per §14 (`resource_type`, `url`, `title`).
- Use `RenameColumn` so no data is dropped.

**Files to change:** `src/CodeBac.Domain/Entities/ContentRevision.cs`, `LearningResource.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/GovernanceConfiguration.cs`, `CurriculumConfiguration.cs`; `src/CodeBac.Application/DTOs/Review/RevisionDtos.cs`; `src/CodeBac.Application/DTOs/Curriculum/LearningResourceDto.cs`; new migration `*_AlignContentRevisionColumns.cs`.

**Dependencies:** A2b.

**Acceptance criteria:** Column names match §14; existing rows survive the rename with their values intact; `revision_number` is `1` for pre-existing rows and unique per content; the resource API still returns a title.

**Tests:** `SchemaTests.ContentRevisionColumns`; `ContentRevisionTests.RevisionNumber_Backfilled`; `.RevisionNumber_IsUniquePerContent`; `ResourceTests.TitleRoundTrip`.

---

#### A3 · RFC 7807 error contract

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

#### A9 · AI tutor/recommendations contract and mock

**Status:** [ ] Not started

**What to do:** Freeze the backend-owned AI contract and ship a deterministic fake so the AI team is not blocking.

**Contract to fix now (§15.7):**

| Call | Request | Response |
|---|---|---|
| `POST /internal/tutor` | `{ message, history[], weakTopics[], lessonId?, language }` | `{ answer, sources[{ sourceType, sourceId, title }], outOfScope }` |
| `POST /internal/code-review` | `{ exerciseStatement, language, sourceCode, testResults }` | `{ feedback }` |
| `POST /internal/hint` | `{ exerciseStatement, sourceCode?, hintNumber, language }` | `{ hint }` |
| `POST /internal/recommendations` | `{ weakTopics[], candidateLessons[] }` | `{ recommendations[{ lessonId, reason }] }` |
| `POST /internal/generate-questions` | `{ lessonId, count, difficulty }` | `{ questions[] }` |
| `POST /internal/index` | `{ sourceType, sourceId, text, metadata }` | `{ chunksIndexed }` |
| `GET /internal/health` | — | `{ ok }` |

**Protocol rules:** shared secret in `X-Internal-Key` (from configuration, never logged); `X-Correlation-Id` forwarded; bounded timeout from configuration; errors use the same Problem Details shape; the backend never trusts AI output — validate IDs, cap lengths, and persist sources with the interaction.

**Mock requirements:** deterministic tutor answer with two sources and a forced `outOfScope` mode; hint text differs for hint 1 and hint 2 and the fake can be forced to fail; recommendations echo the first candidate with a reason; question generation returns two valid drafts; code review returns feedback and can be forced to fail.

**Files to change:** `src/CodeBac.Application/Interfaces/IAiService.cs`; new/updated `src/CodeBac.Application/DTOs/Ai/*` (`TutorRequestDto`, `TutorResponseDto`, `TutorSourceDto`, `HintRequestDto`, `HintResponseDto`, `CodeReviewRequestDto`, `CodeReviewResponseDto`, `RecommendationRequestDto`, `RecommendationResponseDto`, `RecommendedLessonDto`, `GenerateQuestionsRequestDto`, `GeneratedQuestionDto`, `IndexContentRequestDto`, `IndexContentResponseDto`); `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.WebApi/Program.cs`; `src/CodeBac.WebApi/Extensions/ServiceCollectionExtensions.cs`; `tests/CodeBac.IntegrationTests/Fakes/FakeAiService.cs` and `FakeAiHandler.cs`; `artifacts/ai-contract/README.md` with JSON examples.

**Dependencies:** A3.

**Acceptance criteria:** `IAiService` exposes typed methods for all seven calls; the backend compiles and all existing AI paths use the typed client; with `AiService:BaseUrl` unset, tutor, hint, and recommendation paths degrade gracefully; the fake server is reusable by Phase D integration tests.

**Tests:** `AiContractTests.Tutor_RequestResponse_RoundTrips`; `.Tutor_OutOfScope_And_Sources_AreParsed`; `.Hint_HintNumber1_And_2_Differ`; `.Recommendations_EchoCandidate`; `.GenerateQuestions_ReturnsDrafts`; `.Timeout_Returns503_OrFallback`; `.InternalKey_And_CorrelationId_AreSent`.

**Phase A gate:** A1–A9 tests green; build 0 warnings and 0 errors; one clean-database migration run; a smoke test of register → login → profile against the fake AI.

---

### Phase B — Business rules and points

#### B1 · Exercise terminal states and `Attempted`

**Status:** [ ] Not started

**What to do:** Add the derived exercise state machine `NotStarted → InProgress → Solved` or `Attempted`.

- `Attempted` means all 5 submissions were consumed and none was correct (spec §9.3).
- Both `Solved` and `Attempted` are terminal. An `Attempted` exercise can never later become `Solved`, because no submission budget remains.
- `GET /exercises/{id}` returns `status`, `submissionsUsed`, `submissionsRemaining`, and `hintsUsed`.
- A sixth submission returns `409 ATTEMPT_LIMIT_REACHED` and consumes no attempt.
- The first correct submission locks `Solved`; later submissions never change it.
- Hidden test data is never returned to the student.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Application/DTOs/Exercises/ExerciseDetailDto.cs`, `SubmissionDto.cs`; `src/CodeBac.Domain/Entities/Exercise.cs`, `ExerciseSubmission.cs`, `Progress.cs`; `ProgressStatus` handling.

**Dependencies:** A2a, A2b, A3.

**Acceptance criteria:** Every transition is reachable and tested; a sixth attempt is rejected without consuming quota; `Solved` and `Attempted` are both terminal; reference-solution unlock follows `Attempted`; hidden tests never appear in a response.

**Tests:** `ExerciseStateTests` for `NotStarted → InProgress → Solved`, five failures → `Attempted`, sixth → 409, solution unlock after `Attempted`, and hidden test data absence.

---

#### B2 · Lesson completion per §9.1

**Status:** [ ] Not started

**What to do:** Implement the final lesson rule and the strict points rule.

- **Progression:** mark the lesson `Completed` when every non-deleted exercise is `Solved` **or** `Attempted`. This is what unlocks the next lesson.
- **Progress status:** keep `ProgressStatus` as `NotStarted / InProgress / Completed`; `Completed` means "finished for progression", not "all points earned".
- **Exercise points:** award 20 points only on the first correct submission that makes an exercise `Solved`. `Attempted` awards 0.
- **Lesson bonus:** award 10 points **only when every exercise is `Solved`**. If any exercise is `Attempted`, withhold the bonus permanently — `Attempted` is terminal (B1), so there is no later solve to award it on.
- Set `CompletionPercentage = round(solvedDistinct / totalExercises * 100, 1)` while `InProgress`; set `100` when `Completed`.
- Extract one shared `LessonCompletionService` and points helper; remove duplicated `solvedCount >= totalExercises` logic.
- Manual completion remains available only for lessons with no exercises and awards 10 points once.

**Scoring matrix:**

| Lesson state | Progress status | Next lesson unlocked | Exercise points | Lesson bonus |
|---|---|---|---|---|
| No exercises; manual complete | `Completed` | Yes | — | 10 |
| All exercises `Solved` | `Completed` | Yes | 20 per exercise | 10 |
| Some `Solved`, some `Attempted` | `Completed` | Yes | 20 per solved exercise | 0 (permanently withheld) |
| At least one untouched exercise | `InProgress` | No | 20 per solved exercise | 0 |
| All exercises `Attempted` | `Completed` | Yes | 0 | 0 |

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`, `LessonsController.cs`; new shared `LessonCompletionService` under `src/CodeBac.Application/Services/` or `src/CodeBac.Infrastructure/Services/`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`.

**Dependencies:** B1, A7.

**Acceptance criteria:** The scoring matrix is enforced exactly; a lesson completed with at least one `Attempted` exercise unlocks the next lesson but awards no lesson bonus; no code path awards the bonus after an `Attempted` exercise exists; retries never double-award.

**Tests:** `LessonCompletionTests.AllSolved_AwardsLessonBonus`; `.SomeAttempted_CompletesWithoutBonus`; `.BonusIsNeverAwardedAfterAttempted`; `.UntouchedExercise_StaysInProgress`; `.PartialCompletion_Is80Percent`; `.AllAttempted_CompletesForProgression`; `.RetryFinalSubmission_DoesNotDoubleAward`; `.NoExerciseManualCompletion_AwardsTen`.

---

#### B3 · Quiz score policy and points

**Status:** [ ] Not started

**What to do:** Implement the counted-score policy and idempotent quiz points.

- Compute and persist or derive `countedScore` with `Highest` or `Latest` across completed attempts, mirroring mock exams.
- Return `score`, `maxScore`, `countedScore`, `scorePolicy`, `attemptNo`, `attemptsRemaining`, `pointsAwarded`, and `weakTopics`.
- Award 5 points per correct answer in the counted attempt, once per question, with ledger key `quizq:{quizId}:{questionId}`.
- No clawback: a later lower `Latest` score never removes points; a retake never re-awards a question.
- Keep the three-attempt quota and expiry rules.

**Files to change:** `src/CodeBac.WebApi/Controllers/QuizzesController.cs`; `src/CodeBac.Domain/Entities/QuizAttempt.cs`, `QuizAnswer.cs`, `PointsTransaction.cs`; `src/CodeBac.Application/DTOs/Assessments/QuizResultDto.cs`; `src/CodeBac.Application/Options/AssessmentOptions.cs`; `src/CodeBac.WebApi/appsettings.json`.

**Dependencies:** A2a, A7.

**Acceptance criteria:** `Highest` and `Latest` both match their definitions; only correct questions in the counted attempt can award; a retry or concurrent duplicate awards once; a fourth attempt returns 409; points never decrease.

**Tests:** `QuizPolicyTests.Highest_ImprovedAttemptCounted`; `.Latest_LastAttemptCounted`; `.Retry_NoDoubleAward`; `.ConcurrentSubmit_OneAward`; `.PointsAreFivePerCorrect`; `.WrongAndUnanswered_AwardNothing`; `.CountedScoreMatchesPolicy`; `.FourthAttempt_Returns409`.

---

#### B4 · AI review trigger only on correct submission

**Status:** [ ] Not started

**What to do:** Enqueue AI code review only when the submission is correct; keep `ai_feedback = PENDING` until the worker finishes; preserve worker idempotency and retry behaviour.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackQueue.cs`, `AiFeedbackWorker.cs`; `src/CodeBac.Domain/Entities/ExerciseSubmission.cs`.

**Dependencies:** B1, A9.

**Acceptance criteria:** A failing submission never enqueues; a correct one does; a retried request does not duplicate feedback; the worker records a final state.

**Tests:** `AiFeedbackTests.WrongSubmission_DoesNotEnqueue`; `.CorrectSubmission_EnqueuesOnce`; `.Retry_DoesNotDuplicate`; `.Worker_RecordsFinalState`.

---

#### B5 · Progressive hints: ledger, quota, AI with authored fallback

**Status:** [ ] Not started

**What to do:** Own the whole hint flow in one task: the consumption ledger, the two-hint quota, the AI call, and the authored fallback.

- Dedicated `STUDENT_HINT_CONSUMPTIONS` table: `student_id`, `exercise_id`, `hint_number`, `status` (`Pending`/`Consumed`/`Refunded`), `consumed_at`, `idempotency_key`, plus a partial unique index on `(student_id, exercise_id, hint_number) WHERE status IN ('Pending','Consumed')`.
- Hint 1 then hint 2, in order; no skipping.
- Reserve → call AI (`/internal/hint` via the typed `IAiService`) → mark `Consumed`. An authored `HINTS` row is the fallback when the AI call fails or returns nothing; if neither exists, return `503 AI_UNAVAILABLE`.
- A failed call refunds the reservation so the student can retry; a refund never counts against quota.
- A third request returns `409 HINT_LIMIT_REACHED`.
- Count hints from the table, never from `AI_INTERACTIONS.Prompt` strings.
- Hint text must differ by `hintNumber`; validate AI output length and never return raw prompts.

**Files to change:** new `src/CodeBac.Domain/Entities/StudentHintConsumption.cs`; new `src/CodeBac.Infrastructure/Persistence/Configurations/HintConfiguration.cs`; new migration `*_AddHintConsumptions.cs`; `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; new `src/CodeBac.Application/Services/HintService.cs`; `src/CodeBac.Application/DTOs/Exercises/HintResponseDto.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.WebApi/appsettings.json`.

**Dependencies:** B1, A9.

**Acceptance criteria:** Hint 1 and 2 differ; the third request is rejected; an AI failure uses the authored hint; both sources missing returns 503 with no quota burn; a refund allows retry; concurrency cannot exceed two consumptions; the exercise detail exposes the hint count.

**Tests:** `HintTests.FirstAndSecondDiffer`; `.ThirdRequest_Returns409`; `.AiPath_ReturnsHint`; `.AiFailure_UsesAuthoredHint`; `.BothMissing_Returns503`; `.Failure_DoesNotBurnQuota`; `.Refund_AllowsRetry`; `.ThreeConcurrentRequests_OnlyTwoConsume`; `.HintCount_IsExposed`; `.TextDiffersByNumber`.

---

#### B6 · Attempt expiry consistency

**Status:** [ ] Not started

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

**Status:** [ ] Not started

**What to do:** Enforce the parent-linking rules from §9.9.

- A code is single-use; one parent per student; a parent may link multiple students.
- Invalid codes return `INVALID_LINK_CODE`.
- **No expiry.** Keep `expires_at` nullable for a future policy; the validity predicate is `is_used = false AND revoked_at IS NULL AND (expires_at IS NULL OR expires_at > now())`.
- Regeneration revokes every currently valid code for the student and inserts a new code with `expires_at = NULL`.
- Add the partial unique index `UX_PARENT_LINKING_CODES_active` on `student_id WHERE is_used = false AND revoked_at IS NULL`.
- **Rate limit link attempts.** Apply a named `parent-link` limiter keyed by the authenticated parent (falling back to client IP for unauthenticated probes): 5 failed attempts per configured window, `429 RATE_LIMIT_EXCEEDED` with `Retry-After`. Successful links and reads do not consume the budget, and a throttled attempt never locks the student or burns the code.

**Files to change:** `src/CodeBac.WebApi/Controllers/UsersController.cs`, `ParentController.cs`; `src/CodeBac.Domain/Entities/ParentLinkingCode.cs`, `ParentStudentRelationship.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/UserConfiguration.cs`; `src/CodeBac.WebApi/Program.cs` (named limiter policy); `appsettings.json`; new migration `*_AddParentLinkingRevocation.cs`.

**Dependencies:** A2b, A3.

**Acceptance criteria:** A second use fails; a second parent cannot link to the same student; a parent can link two students; invalid codes return the specified error; an old unused code still links; regeneration revokes the prior code; the sixth failed attempt inside the window returns 429 with `Retry-After`; the limiter never blocks a valid code entry made within budget.

**Tests:** `ParentLinkingTests.SecondUse_Fails`; `.SecondParent_FailsCleanly`; `.ParentCanLinkTwoStudents`; `.InvalidCode_ReturnsErrorCode`; `.OldCode_StillLinks`; `.Regenerate_RevokesPriorCode`; `.RepeatedInvalidAttempts_Return429`; `.RetryAfter_IsPresent`; `.SuccessfulLink_DoesNotConsumeBudget`.

---

#### B8 · Leaderboard default: participate, opt out

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

**What to do:** Add `GET /exercises/{id}/submissions` with the student's own history, newest first, paginated, and stripped of hidden test data.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Application/DTOs/Exercises/SubmissionDto.cs`; `src/CodeBac.Domain/Entities/ExerciseSubmission.cs`; `src/CodeBac.Application/Common/PagedResult.cs`.

**Dependencies:** B1, A6.

**Acceptance criteria:** A student sees only their own submissions; another student's `exerciseId` or submission returns 404; hidden test cases are absent; pagination caps apply.

**Tests:** `SubmissionHistoryTests.OwnHistory_IsReturned`; `.OtherStudent_Returns404`; `.HiddenTestData_IsAbsent`; `.Pagination_IsApplied`.

---

#### C2 · Submission review state

**Status:** [ ] Not started

**What to do:** Add `GET /exercises/{id}/submissions/{submissionId}/review` returning `pending`, `available`, or `unavailable` with the AI feedback when it exists.

**Files to change:** `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackWorker.cs`; new `src/CodeBac.Application/DTOs/Exercises/SubmissionReviewDto.cs`.

**Dependencies:** C1, B4.

**Acceptance criteria:** Ownership mismatch returns 404; a queued review returns `pending`; a completed review returns `available` with feedback; a failed or missing review returns `unavailable` without an error.

**Tests:** `SubmissionReviewTests.PendingState`; `.AvailableWithFeedback`; `.UnavailableState`; `.Ownership_Returns404`.

---

#### C3 · Lesson summary

**Status:** [ ] Not started

**What to do:** Add `GET /lessons/{id}/summary` returning the summary cards; return 404 when the lesson is unpublished or soft-deleted.

**Files to change:** `src/CodeBac.WebApi/Controllers/LessonsController.cs`; `src/CodeBac.Domain/Entities/Summary.cs`; new `src/CodeBac.Application/DTOs/Curriculum/LessonSummaryContentDto.cs`.

**Dependencies:** A2a, B2.

**Acceptance criteria:** Published lessons return their summary; unpublished and soft-deleted lessons return 404; no draft content leaks.

**Tests:** `LessonSummaryTests.Published_IsReturned`; `.Unpublished_Returns404`; `.SoftDeleted_Returns404`.

---

#### C4 · Glossary detail and search

**Status:** [ ] Not started

**What to do:** Add `GET /glossary/{id}` and extend `GET /glossary` with `search` and `lessonId` filters, respecting soft delete.

**Files to change:** `src/CodeBac.WebApi/Controllers/GlossaryController.cs`; `src/CodeBac.Domain/Entities/GlossaryTerm.cs`, `LessonGlossaryTerm.cs`; `src/CodeBac.Application/DTOs/Curriculum/GlossaryTermDto.cs`; `GlossaryConfiguration.cs`.

**Dependencies:** A2b, A6.

**Acceptance criteria:** Detail returns 404 for missing or deleted terms; the lesson filter returns only linked terms; search is case-insensitive and Arabic-normalised; pagination applies.

**Tests:** `GlossaryTests.Detail_Returns404WhenMissing`; `.LessonFilter`; `.Search_IsNormalised`; `.SoftDeleted_IsExcluded`.

---

#### C5 · Quiz list and quota

**Status:** [ ] Not started

**What to do:** Add `GET /quizzes?lessonId=&unitId=` showing attempts used out of three and the best or latest score according to the configured policy. Add the spec route `POST /quizzes/{id}/attempts` as an alias of the current `/start` route.

**Files to change:** `src/CodeBac.WebApi/Controllers/QuizzesController.cs`; `src/CodeBac.Domain/Entities/Quiz.cs`, `QuizAttempt.cs`; new `src/CodeBac.Application/DTOs/Assessments/QuizListItemDto.cs`.

**Dependencies:** B3, A6.

**Acceptance criteria:** Filters work independently and together; quota display matches the policy; no answer keys are returned; both `POST /quizzes/{id}/attempts` and the `/start` alias create exactly one attempt.

**Tests:** `QuizListTests.FilterByLesson`; `.FilterByUnit`; `.QuotaDisplay`; `.NoAnswerKeys`; `.StartRouteAlias`.

---

#### C6 · Save quiz answers

**Status:** [ ] Not started

**What to do:** Add `PUT /quizzes/{id}/attempts/{attemptId}/answers` to save answers while an attempt is in progress.

**Files to change:** `src/CodeBac.WebApi/Controllers/QuizzesController.cs`; `src/CodeBac.Domain/Entities/QuizAnswer.cs`, `QuizAttempt.cs`; new `src/CodeBac.Application/DTOs/Assessments/SaveAnswersDto.cs`.

**Dependencies:** B3, B6, A7.

**Acceptance criteria:** A student can save only their own in-progress attempt; an expired attempt returns 409; repeated saves are idempotent; an unknown attempt returns 404.

**Tests:** `QuizAnswerSaveTests.OwnAttempt_Saves`; `.OtherStudent_Returns404`; `.Expired_Returns409`; `.RepeatedSave_IsIdempotent`.

---

#### C7 · Mock exam detail

**Status:** [ ] Not started

**What to do:** Add `GET /mock-exams/{id}` returning exam detail and questions without answer keys. Add the spec route `POST /mock-exams/{id}/attempts` as an alias of the current `/start` route.

**Files to change:** `src/CodeBac.WebApi/Controllers/MockExamsController.cs`; `src/CodeBac.Domain/Entities/MockExam.cs`, `MockExamQuestion.cs`; new `src/CodeBac.Application/DTOs/Assessments/MockExamDetailDto.cs`.

**Dependencies:** A2a.

**Acceptance criteria:** The response contains no `correctAnswer` or explanation fields; a missing exam returns 404; question order is stable; both `POST /mock-exams/{id}/attempts` and the `/start` alias create exactly one attempt.

**Tests:** `MockExamDetailTests.NoAnswerKeys`; `.Missing_Returns404`; `.QuestionOrder_IsStable`; `.StartRouteAlias`.

---

### Phase D — AI features, part 1

#### D1 · Recommendation pipeline

**Status:** [ ] Not started

**What to do:** Build the recommendation pipeline that feeds C9. It runs **after** the grading transaction commits, never inside it.

- Compute weak topics, then candidate lessons from the same unit/lesson pool, excluding completed lessons.
- Grading (quiz or mock exam) commits first and returns immediately with `recommendationsStatus: "pending"`. The request path never awaits the AI.
- After commit, enqueue a recommendation job carrying the attempt id. The job calls `/internal/recommendations`, validates the returned lesson ids, applies the deterministic fallback ranking when the call fails, and persists `LEARNING_RECOMMENDATIONS`.
- The job is idempotent per attempt (unique key `quiz:{attemptId}` / `mock:{attemptId}`), retries with backoff, and records a terminal status.
- No AI call may occur while the grading transaction is open: the fake AI records call ordering in tests, and the commit completes before any request leaves the process.
- If the AI and the fallback both fail, the status becomes `"unavailable"`; the quiz result still succeeds.

**Files to change:** new `src/CodeBac.Application/Interfaces/IRecommendationService.cs` and its Infrastructure implementation; new `src/CodeBac.Infrastructure/BackgroundJobs/RecommendationQueue.cs`, `RecommendationWorker.cs`; `src/CodeBac.WebApi/Controllers/QuizzesController.cs`, `MockExamsController.cs`, `ProgressController.cs`; `src/CodeBac.Domain/Entities/LearningRecommendation.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`; `src/CodeBac.WebApi/appsettings.json`; `tests/CodeBac.IntegrationTests/Fakes/FakeAiService.cs` (call-order recording).

**Dependencies:** A9, B3.

**Acceptance criteria:** A weak topic produces at least one candidate; the AI is only called after the grading transaction commits; the submit response returns `recommendationsStatus: "pending"` without waiting for the AI; the worker persists rows; an AI failure uses the fallback; retries do not duplicate rows; completed lessons are excluded.

**Tests:** `RecommendationTests.WeakTopic_ProducesCandidate`; `.AiCalledAfterCommit_NotDuringTransaction`; `.Submit_ReturnsPendingStatus`; `.Worker_PersistsRows`; `.AiFailure_UsesFallback`; `.Retry_NoDuplicates`; `.CompletedLessons_Excluded`; `.BothFailures_StatusUnavailable`.

---

#### D2 · Tutor contract depth and step-by-step solver mode

**Status:** [ ] Not started

**What to do:** Send the full tutor request, persist the structured response, and ship the step-by-step solver as a tutor mode rather than a new endpoint.

- Send `lessonId`, `weakTopics[]`, `history[]`, `language`, and `mode` (`tutor` | `solver`).
- Parse `outOfScope` and structured `sources[]`; persist sources with the interaction.
- **Solver mode:** answers Socratically (guiding steps, not the final code). It must not reveal the full solution before the student has attempted the exercise (`Attempted` or `Solved` in B1); afterwards a full walkthrough is allowed.
- Map timeout or unavailability to `503 AI_UNAVAILABLE` while keeping lesson and quiz flows alive.
- Send no PII to the AI service.

**Files to change:** `src/CodeBac.WebApi/Controllers/AiController.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.Domain/Entities/AiInteraction.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/AiConfiguration.cs`; `src/CodeBac.Application/DTOs/Ai/TutorDtos.cs`.

**Dependencies:** A9, B1.

**Acceptance criteria:** Sources are persisted; out-of-scope answers are handled; timeouts return 503; history is included; no PII leaves the backend; solver mode returns a Socratic answer and withholds the full solution until an attempt exists.

**Tests:** `TutorTests.Sources_ArePersisted`; `.OutOfScope_IsHandled`; `.Timeout_Returns503`; `.History_IsIncluded`; `.NoPii_IsSent`; `SolverTests.SocraticAnswer`; `.NoFullSolutionBeforeAttempt`; `.FullWalkthroughAfterAttempt`.

---

### Phase C — Student-facing endpoints, part 2

#### C8 · Tutor history

**Status:** [ ] Not started

**What to do:** Add `GET /ai/tutor/history?lessonId=&page=` returning the student's own interactions, paginated.

**Files to change:** `src/CodeBac.WebApi/Controllers/AiController.cs`; `src/CodeBac.Domain/Entities/AiInteraction.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/AiConfiguration.cs`; new `src/CodeBac.Application/DTOs/Ai/TutorHistoryDto.cs`.

**Dependencies:** D2, A6.

**Acceptance criteria:** Only the caller's interactions are returned; the lesson filter works; pagination caps apply; no PII or internal prompt text is exposed.

**Tests:** `TutorHistoryTests.OwnOnly`; `.LessonFilter`; `.Pagination`; `.NoInternalPromptLeak`.

---

#### C9 · Recommendations endpoint

**Status:** [ ] Not started

**What to do:** Add `GET /recommendations` returning the latest recommendations with reasons and a stable order.

**Files to change:** `src/CodeBac.WebApi/Controllers/ProgressController.cs`; `src/CodeBac.Domain/Entities/LearningRecommendation.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`; new `src/CodeBac.Application/DTOs/Progress/RecommendationDto.cs`.

**Dependencies:** D1, A6.

**Acceptance criteria:** Empty state returns an empty list, not an error; ordering is newest first; only the caller's rows are returned.

**Tests:** `RecommendationEndpointTests.EmptyState`; `.NewestFirst`; `.Ownership`.

---

#### C10 · Gamification dashboard

**Status:** [ ] Not started

**What to do:** Add `GET /gamification/me` returning points, current badge, next threshold, streak, and the caller's leaderboard rank. Expose `GET /gamification/points-history` as the spec name and keep `/points` as an alias.

**Files to change:** `src/CodeBac.WebApi/Controllers/GamificationController.cs`; `src/CodeBac.Domain/Entities/StudentProfile.cs`, `PointsTransaction.cs`, `Badge.cs`, `Streak.cs`; new `src/CodeBac.Application/DTOs/Gamification/GamificationMeDto.cs`.

**Dependencies:** B8, A6.

**Acceptance criteria:** Thresholds match the badge rules; a student without a profile gets a defined empty state; the own rank matches the leaderboard query; the points-history route works under both names.

**Tests:** `GamificationMeTests.PointsAndBadge`; `.NextThreshold`; `.NoProfile_EmptyState`; `.OwnRank`; `.PointsHistoryAlias`.

---

#### C11 · Community post detail

**Status:** [ ] Not started

**What to do:** Add `GET /community/posts/{id}` returning the post with answers in chronological order and the best answer pinned.

**Files to change:** `src/CodeBac.WebApi/Controllers/CommunityController.cs`; `src/CodeBac.Domain/Entities/CommunityPost.cs`, `CommunityAnswer.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/CommunityConfiguration.cs`; new `src/CodeBac.Application/DTOs/Community/PostDetailDto.cs`.

**Dependencies:** A2b, A6.

**Acceptance criteria:** A missing or deleted post returns 404; answers are chronological with the best answer first; pagination applies to long threads.

**Tests:** `CommunityPostDetailTests.NotFound`; `.BestAnswerPinned`; `.DeletedPost_Returns404`; `.ChronologicalAnswers`.

---

#### C12 · Community answer moderation

**Status:** [ ] Not started

**What to do:** Add `DELETE /community/answers/{id}` for admin moderation with a soft delete and audit entry.

**Files to change:** `src/CodeBac.WebApi/Controllers/CommunityController.cs`; `src/CodeBac.Domain/Entities/CommunityAnswer.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/CommunityConfiguration.cs`; `src/CodeBac.Domain/Entities/AuditLog.cs`.

**Dependencies:** A2b, A3.

**Acceptance criteria:** Admin only; a missing answer returns 404; the answer is soft-deleted and hidden from students; an audit row is written.

**Tests:** `CommunityModerationTests.AdminOnly`; `.Missing_Returns404`; `.SoftDeleted_IsHidden`; `.AuditRow_IsWritten`.

---

#### C13 · Unified search

**Status:** [ ] Not started

**What to do:** Add `GET /search?q=` searching lessons, glossary terms, and exercises, with results grouped by category.

**Files to change:** new `src/CodeBac.WebApi/Controllers/SearchController.cs` and `src/CodeBac.Application/Services/SearchService.cs`; `src/CodeBac.Application/DTOs/Search/SearchResultDto.cs`; `CurriculumConfiguration.cs`, `GlossaryConfiguration.cs`, `ExerciseConfiguration.cs`.

**Dependencies:** A2b, A6.

**Acceptance criteria:** An empty query returns `400 VALIDATION_ERROR`; results are categorised; soft-deleted content is excluded; the query meets the §NFR latency target.

**Tests:** `SearchTests.EmptyQuery`; `.Categorisation`; `.SoftDeleted_IsExcluded`; `.LatencyBudget`.

---

#### C14 · Progress overview

**Status:** [ ] Not started

**What to do:** Add `GET /progress/overview` as the canonical progress summary: overall, per-unit, points, streak, and badges.

**Files to change:** `src/CodeBac.WebApi/Controllers/ProgressController.cs`; `src/CodeBac.Domain/Entities/Progress.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/ProgressConfiguration.cs`; new `src/CodeBac.Application/DTOs/Progress/ProgressOverviewDto.cs`.

**Dependencies:** B2, A6.

**Acceptance criteria:** Overall and per-unit values match the underlying progress rows; points match the ledger; a new student gets a zeroed but valid response.

**Tests:** `ProgressOverviewTests.MatchesProgressRows`; `.PointsMatchLedger`; `.NewStudent_Zeroed`.

---

#### C15 · Parent dashboard alias

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

**What to do:** Add descriptors for `subjects`, `units`, and `glossary` using the E1 contract.

**Files to change:** `src/CodeBac.Infrastructure/ContentManagement/Descriptors/SubjectDescriptor.cs`, `UnitDescriptor.cs`, `GlossaryDescriptor.cs`; registry registration; related snapshot DTOs.

**Dependencies:** E1.

**Acceptance criteria:** Each descriptor validates, creates, and updates its type; required relationships (unit → subject, glossary → lesson links) are checked; registry resolution works.

**Tests:** `SubjectDescriptorTests`; `UnitDescriptorTests`; `GlossaryDescriptorTests` (valid, missing field, create, update).

---

#### E3 · Descriptors: resources, summaries, questions

**Status:** [ ] Not started

**What to do:** Add descriptors for `resources`, `summaries`, and `questions`.

**Files to change:** `src/CodeBac.Infrastructure/ContentManagement/Descriptors/ResourceDescriptor.cs`, `SummaryDescriptor.cs`, `QuestionDescriptor.cs`; registry registration; related snapshot DTOs.

**Dependencies:** E1.

**Acceptance criteria:** Each descriptor validates, creates, and updates; question options are created and replaced atomically; a question without options is rejected.

**Tests:** `ResourceDescriptorTests`; `SummaryDescriptorTests`; `QuestionDescriptorTests` (valid, missing options, create, update).

---

#### E4 · Descriptors: exercises, quizzes, mock exams

**Status:** [ ] Not started

**What to do:** Add descriptors for `exercises`, `quizzes`, and `mock-exams`.

**Files to change:** `src/CodeBac.Infrastructure/ContentManagement/Descriptors/ExerciseDescriptor.cs`, `QuizDescriptor.cs`, `MockExamDescriptor.cs`; registry registration; related snapshot DTOs.

**Dependencies:** E1.

**Acceptance criteria:** Each descriptor validates, creates, and updates; exercise test cases and quiz/mock-exam questions are handled as nested collections; invalid nested data is rejected.

**Tests:** `ExerciseDescriptorTests`; `QuizDescriptorTests`; `MockExamDescriptorTests` (valid, invalid nested data, create, update).

---

#### E5 · Admin content read

**Status:** [ ] Not started

**What to do:** Add `GET /admin/content/{type}?status=&page=` for Admin and Reviewer, including pending, published, and deleted rows, with pagination and filters.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Application/DTOs/Review/RevisionDtos.cs`; `ContentTypeRegistry`.

**Dependencies:** E1, A6.

**Acceptance criteria:** Status filters work; pagination caps apply; deleted rows are visible only through the admin surface; unsupported types return 400.

**Tests:** `AdminContentReadTests.Filters`; `.Pagination`; `.DeletedRowsVisibleToAdmin`; `.UnsupportedType_Returns400`.

---

#### E6 · Admin content create

**Status:** [ ] Not started

**What to do:** Add `POST /admin/content/{type}` that validates the snapshot and creates a **pending revision only** with `content_id = NULL`. No live row is created.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `ContentTypeRegistry`; `src/CodeBac.Domain/Entities/ContentRevision.cs`; `RevisionDtos.cs`.

**Dependencies:** E1, E5, A8.

**Acceptance criteria:** No student-visible content exists before approval; the revision persists with `content_id = NULL`; a validation failure creates no revision.

**Tests:** `AdminContentCreateTests.NoLiveRowBeforeApproval`; `.NullContentId_IsPersisted`; `.ValidationFailure_NoRevision`.

---

#### E7 · Admin content update

**Status:** [ ] Not started

**What to do:** Add `PUT /admin/content/{type}/{id}` that creates a pending revision with `content_id = id` while the published row stays unchanged.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `ContentTypeRegistry`; `ContentRevision.cs`; `RevisionDtos.cs`.

**Dependencies:** E6.

**Acceptance criteria:** A revision is created; the live row is unchanged; `revision_number` increments per content item; an unknown id returns 404.

**Tests:** `AdminContentUpdateTests.RevisionCreated`; `.LiveRowUnchanged`; `.RevisionNumberIncrements`; `.UnknownId_Returns404`.

---

#### E8 · Admin content soft delete

**Status:** [ ] Not started

**What to do:** Add `DELETE /admin/content/{type}/{id}` that sets `IsDeleted`, `DeletedAt`, and `DeletedBy`, hides the row from student views, and writes an audit entry.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Domain/Common/ISoftDeletable.cs`; entity configurations; `src/CodeBac.Domain/Entities/AuditLog.cs`.

**Dependencies:** E7, A2b.

**Acceptance criteria:** The row is hidden from students and visible to admins; the audit row is written; a second delete is idempotent.

**Tests:** `AdminSoftDeleteTests.HiddenFromStudents`; `.VisibleToAdmin`; `.AuditWritten`; `.Idempotent`.

---

#### E9 · Admin content restore

**Status:** [ ] Not started

**What to do:** Add `POST /admin/content/{type}/{id}/restore` to clear the soft-delete fields and write an audit entry.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; entity configurations; `AuditLog.cs`.

**Dependencies:** E8.

**Acceptance criteria:** Restored content is visible again; restore is idempotent; an audit row is written.

**Tests:** `AdminRestoreTests.RestoredContent_IsVisible`; `.IdempotentRestore`; `.AuditWritten`.

---

#### E10 · Revision numbering and submit

**Status:** [ ] Not started

**What to do:** Add `POST /admin/revisions/{id}/submit` to move `Draft → PendingReview` after validation.

- `revision_number` is monotonic per `(content_type, content_id)` under `pg_advisory_xact_lock`.
- A `NULL` content id is allowed and gets its number at approval.
- Invalid snapshots are blocked; non-owners are forbidden.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`, `ReviewController.cs`; `src/CodeBac.Domain/Entities/ContentRevision.cs`; `ContentTypeRegistry`; `RevisionDtos.cs`.

**Dependencies:** E6, E7, A8.

**Acceptance criteria:** A valid draft moves to `PendingReview`; an invalid snapshot is blocked; a non-owner gets 403; revision numbers never collide.

**Tests:** `RevisionSubmitTests.ValidDraft_MovesToPendingReview`; `.InvalidSnapshot_IsBlocked`; `.NonOwner_Returns403`; `.RevisionNumbers_AreMonotonic`.

---

#### E11a · Approval apply for all registered types

**Status:** [ ] Not started

**What to do:** Expand approval from `lesson`/`exercise`/`question` to every registered content type, and make create-on-null vs update explicit.

- `ApplySnapshotAsync` resolves the descriptor from `ContentTypeRegistry` and applies the snapshot for all ten types.
- If `content_id` is `NULL` (A8), approval creates the entity, assigns the generated id back to the revision, and applies the snapshot.
- If `content_id` is populated, approval updates that entity and never inserts a duplicate.
- `ContentReview` and `AuditLog` rows are written in the same transaction as the apply.
- A second approval returns `409 REVISION_NOT_PENDING`.

**Files to change:** `src/CodeBac.WebApi/Controllers/ReviewController.cs`; `src/CodeBac.Infrastructure/ContentManagement/*`; `src/CodeBac.Domain/Entities/ContentReview.cs`; `RevisionDtos.cs`.

**Dependencies:** E10, E2, E3, E4.

**Acceptance criteria:** Every type completes draft → submit → approve; new-content approval creates exactly one row and sets `content_id`; update approval does not duplicate; a reused revision id cannot publish twice.

**Tests:** `ReviewPipelineTests` parameterised over all ten types (create and update); `.NewContent_CreatesExactlyOnce`; `.DoubleApproval_Returns409`.

---

#### E11b · Revision diff endpoint

**Status:** [ ] Not started

**What to do:** Add `GET /review/revisions/{id}` returning a field-level diff between the pending snapshot and the currently published row.

- Diff is computed through the descriptor so every type renders consistently.
- New-content revisions (`content_id = NULL`) diff against an empty published state.
- The response never exposes fields the reviewer may not see, and it never mutates state.

**Files to change:** `src/CodeBac.WebApi/Controllers/ReviewController.cs`; `src/CodeBac.Infrastructure/ContentManagement/*`; `RevisionDtos.cs`.

**Dependencies:** E11a.

**Acceptance criteria:** The diff lists added, changed, and removed fields; a new-content revision diffs against empty; an unknown revision returns 404; a reviewer and an admin see the same diff.

**Tests:** `ReviewDiffTests.ChangedFields_AreListed`; `.NewContent_DiffsAgainstEmpty`; `.UnknownRevision_Returns404`; `.DiffIsReadOnly`.

---

#### E11c · Re-index marker on approval

**Status:** [ ] Not started

**What to do:** Emit a re-index marker for the AI RAG pipeline whenever content is published.

- Add a `CONTENT_REINDEX_QUEUE` table (`content_type`, `content_id`, `reason`, `created_at`, `processed_at NULL`).
- Approval inserts exactly one pending row per published entity, inside the approval transaction.
- Add a partial index for unprocessed rows.

**Files to change:** new `src/CodeBac.Domain/Entities/ContentReindexQueue.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/GovernanceConfiguration.cs`; new migration `*_AddContentReindexQueue.cs`; `src/CodeBac.WebApi/Controllers/ReviewController.cs`.

**Dependencies:** E11a.

**Acceptance criteria:** Each approval writes one unprocessed row; a rollback leaves none; re-approving the same entity writes one row per publication event; `processed_at` stays `NULL` until the AI service consumes it.

**Tests:** `ReindexMarkerTests.InsertedOnApproval`; `.RollbackLeavesNoRow`; `.OneRowPerPublish`; `.UnprocessedIndexExists`.

---

#### E12 · Request-changes and resubmit

**Status:** [ ] Not started

**What to do:** Rename `POST /review/revisions/{id}/reject` to `/request-changes` (keep the old route as an alias) and require a comment. Add `PUT /admin/revisions/{id}` for resubmission only when changes were requested.

**Files to change:** `src/CodeBac.WebApi/Controllers/ReviewController.cs`, `AdminController.cs`; `RevisionDtos.cs`; `ContentRevision.cs`.

**Dependencies:** E11a.

**Acceptance criteria:** A request-changes without a comment returns 400; resubmission is allowed only in `ChangesRequested`; other states return 409; the snapshot is revalidated.

**Tests:** `RequestChangesTests.CommentRequired`; `.ResubmitOnlyWhenRequested`; `.OtherStates_Return409`; `.SnapshotRevalidated`.

---

#### E13 · Audit log read

**Status:** [ ] Not started

**What to do:** Add `GET /admin/audit-log?page=` and ensure every admin and review action writes an `AuditLog` row with the correlation id.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Domain/Entities/AuditLog.cs`; `src/CodeBac.Infrastructure/Persistence/Configurations/GovernanceConfiguration.cs`; new `src/CodeBac.Application/DTOs/Review/AuditLogDto.cs`.

**Dependencies:** E8, E9, E10, E11a, E11b, E11c, E12.

**Acceptance criteria:** The log is paginated; every action type is represented; the correlation id is present; only Admin can read it.

**Tests:** `AuditLogTests.Pagination`; `.ActionCoverage`; `.CorrelationPresent`; `.AdminOnly`.

---

#### E14 · Reviewer administration

**Status:** [ ] Not started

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

**Status:** [ ] Not started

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

**Status:** [ ] Not started

**What to do:** Add the cross-type regression matrix covering RBAC, validation, publish gating, restore, audit, diff, and request-changes for all ten types. This complements, and does not replace, the per-task tests.

**Files to change:** `tests/CodeBac.IntegrationTests/AdminSurfaceMatrixTests.cs`; test fixtures for admin and reviewer identities; documentation of the matrix in `docs/`.

**Dependencies:** E1–E15.

**Acceptance criteria:** Every type completes the full lifecycle; no student-visible change happens before approval; every action writes an audit row; the matrix is green.

**Tests:** `AdminSurfaceMatrixTests` parameterised over all ten types and every admin action.

**Phase E gate:** every content type can complete the full lifecycle; nothing is student-visible before approval; every admin and review action is audited.

---

### Phase D — AI features, part 2

#### D4 · AI code review retrieval

**Status:** [ ] Not started

**What to do:** Store AI feedback for correct submissions and expose it through C2 as `pending`, `available`, or `unavailable`.

**Files to change:** `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackWorker.cs`; `src/CodeBac.WebApi/Controllers/ExercisesController.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `SubmissionReviewDto.cs`.

**Dependencies:** C2, B4, A9.

**Acceptance criteria:** Feedback is stored only for correct submissions; C2 transitions from pending to available; an AI failure yields unavailable without failing the request; no feedback exists for wrong submissions.

**Tests:** `CodeReviewTests.EndToEnd_WithFakeAi`; `.PendingToAvailable`; `.Failure_Unavailable`; `.WrongSubmission_NoFeedback`.

---

#### D5 · AI question generator hardening

**Status:** [ ] Not started

**What to do:** Make generated questions become **pending revisions with `content_id = NULL`** and never publish directly. Reviewer approval creates the question and its options through the E11 pipeline.

**Files to change:** `src/CodeBac.WebApi/Controllers/AdminController.cs`; `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`; `src/CodeBac.WebApi/Controllers/ReviewController.cs`; `ContentTypeRegistry`; `RevisionDtos.cs`.

**Dependencies:** E11a, A8, A9.

**Acceptance criteria:** Generation creates drafts only; no live question exists before approval; approval creates exactly one question with its options; an invalid AI payload is rejected.

**Tests:** `QuestionGenerationTests.CreatesDraftsOnly`; `.NoLiveQuestionBeforeApproval`; `.ApprovalCreatesQuestionAndOptions`; `.InvalidPayload_IsRejected`.

---

### Phase F — NFR, security, and resilience

#### F1 · HTTP resilience for AI and runner

**Status:** [ ] Not started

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

**Status:** [ ] Not started

**What to do:** Add the AI rate-limit policy on `/ai/*`, keep the auth and code-execution policies, and return `Retry-After` with 429.

**Files to change:** `src/CodeBac.WebApi/Program.cs`; rate-limiter configuration in `ServiceCollectionExtensions.cs`; `appsettings.json`.

**Dependencies:** A3.

**Acceptance criteria:** The threshold is enforced; `Retry-After` is present; per-role or per-user keys are used where required; existing policies still work.

**Tests:** `RateLimitTests.Threshold`; `.RetryAfterHeader`; `.PerRoleKey`.

---

#### F3 · Security hardening

**Status:** [ ] Not started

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

**Status:** [ ] Not started

**What to do:** Ensure multi-table operations use one transaction and the isolation level required by §6.3 (or a documented advisory-lock equivalent).

**Files to change:** controllers and services that write multiple tables (`ExercisesController`, `QuizzesController`, `ReviewController`); `src/CodeBac.Infrastructure/Persistence/CodeBacDbContext.cs`.

**Dependencies:** B2, B3, E15.

**Acceptance criteria:** An injected failure rolls back all tables; concurrent operations preserve invariants; no partial rows remain.

**Tests:** `ReliabilityTests.InjectedFailure_RollsBackAll`; `.ConcurrentOperations_PreserveInvariants`.

---

#### F5 · Performance

**Status:** [ ] Not started

**What to do:** Review indexes for all list and filter paths, measure read and transactional latency against the spec targets, and update the load profile.

**Files to change:** entity configurations/indexes; `tests/load`; `tests/load/RESULTS.md`.

**Dependencies:** C1–C15, F1.

**Acceptance criteria:** Read and transactional latency meet the §NFR targets; the load profile covers the new endpoints; results are recorded as evidence.

**Tests:** `LoadProfileTests`; recorded results in `RESULTS.md`.

---

#### F6 · Observability

**Status:** [ ] Not started

**What to do:** Emit the correlation id on every response and outbound call, and add structured logs for auth, points, attempts, and admin actions.

**Files to change:** `src/CodeBac.WebApi/Middleware/CorrelationIdMiddleware.cs`; logging configuration in `Program.cs`; `AuthController.cs`, points services, `ExercisesController.cs`, `ReviewController.cs`.

**Dependencies:** A6, F1.

**Acceptance criteria:** Log fields are present; correlation propagates to AI and runner calls; no secrets or PII are logged.

**Tests:** `ObservabilityTests.LogFields`; `.CorrelationPropagation`; `.NoSecretsLogged`.

**Phase F gate:** resilience, rate limiting, and security checks pass; latency and observability evidence is recorded.

---

### Phase G — CI, concurrency, and coverage

#### G2 · Concurrency suite

**Status:** [ ] Not started

**What to do:** Extend `ConcurrencyRaceTests` to cover quiz retry and double submit, the hint cap, idempotency keys, lesson completion points, admin double approval, and refresh-token reuse.

**Files to change:** `tests/CodeBac.IntegrationTests/ConcurrencyRaceTests.cs`; shared test helpers.

**Dependencies:** B2, B3, B5, A7, E15.

**Acceptance criteria:** Every race produces one side effect and no partial rows; failures are deterministic and reproduce locally.

**Tests:** the extended `ConcurrencyRaceTests`.

---

#### G3 · Coverage-gap closure

**Status:** [ ] Not started

**What to do:** Measure line and branch coverage on Domain and Application logic and add the missing unit tests: score policy, points calculator, streak transitions, weak-topic threshold, attempt limits, lesson gating, and badge thresholds.

**Files to change:** `tests/CodeBac.Domain.Tests/`; `tests/CodeBac.IntegrationTests/` where a unit test is not possible; coverage configuration.

**Dependencies:** A1–E16.

**Acceptance criteria:** At least 80% of core business logic is covered; every calculator and policy has a unit test.

**Tests:** `CoverageReport`; the added unit tests.

---

#### G4 · OpenAPI and traceability sync

**Status:** [ ] Not started

**What to do:** Regenerate `artifacts/openapi.json`, update the §15/§26 mapping and this plan's status, and contract-test the generated document against the endpoint matrix.

**Files to change:** `artifacts/openapi.json`; `docs/` traceability document; `tests/CodeBac.IntegrationTests/OpenApiContractTests.cs`.

**Dependencies:** C1–C15, E16.

**Acceptance criteria:** The generated document contains every endpoint and status code; the drift check passes; the traceability matrix is current.

**Tests:** `OpenApiContractTests.MatchesEndpointMatrix`; `.NoUndeclaredStatusCodes`.

---

#### G5 · Load profile and evidence

**Status:** [ ] Not started

**What to do:** Update the load profile for the new endpoints and record baseline latency evidence.

**Files to change:** `tests/load`; `tests/load/RESULTS.md`; CI artifact upload.

**Dependencies:** F5.

**Acceptance criteria:** The profile covers the student, parent, and admin journeys; results are recorded and reproducible.

**Tests:** the load scripts; recorded results.

**Phase G gate:** CI is green on a clean clone; the concurrency suite is green; coverage meets the core-logic target; OpenAPI drift is enforced.

---

### Phase H — Deployment and operations

#### H2 · Textbook references support

**Status:** [ ] Not started

**What to do:** Expose the `textbook_reference`, `estimated_duration`, and `difficulty` columns added in A2 through the relevant read DTOs. The content team fills the data.

**Files to change:** `LessonDetailDto.cs`, `LessonSummaryDto.cs`, `QuestionDto.cs`, `ExerciseDetailDto.cs`; projections in `LessonsController.cs`, `ExercisesController.cs`, `QuizzesController.cs`.

**Dependencies:** A2a.

**Acceptance criteria:** The fields round-trip through the API; missing values are omitted or null, not invented; the seed still passes.

**Tests:** `TextbookReferenceTests.RoundTrip`; `.MissingValue_IsNull`.

---

#### H3 · Render deployment

**Status:** [ ] Not started

**What to do:** Deploy the API and runner to Render in Frankfurt, configure secrets, set CORS for the Vercel frontend, and add health checks.

**Files to change:** `render.yaml`; `Dockerfile`; `src/CodeBac.WebApi/appsettings.json`; `DEPLOYMENT.md`.

**Dependencies:** F1, F3, G1.

**Acceptance criteria:** The API and runner are healthy; migrations apply on deploy; CORS allows the frontend origin; secrets are not committed.

**Tests:** deployment smoke test: health, register, login, one lesson read, one code run.

---

#### H6 · Schema artifact

**Status:** [ ] Not started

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
| Auth | `POST /auth/register/student` | ⚠️ no `confirmPassword` | A4 |
| Auth | `POST /auth/register/parent` | ⚠️ no `confirmPassword` | A4 |
| Auth | `POST /auth/verify-email` | ⚠️ GET alias | A4 |
| Auth | `POST /auth/resend-verification` | ⚠️ `/resend-confirmation` | A4 |
| Auth | `POST /auth/login` | ✅ shape ⚠️ | A4 |
| Auth | `POST /auth/refresh` | ✅ | — |
| Auth | `POST /auth/logout` | ✅ | — |
| Auth | `POST /auth/forgot-password` | ✅ | — |
| Auth | `POST /auth/reset-password` | ✅ | — |
| Auth | `POST /auth/change-password` | ❌ | A4 |
| Auth | `GET /auth/google` | ❌ | **Deferred `DEF-1`** |
| Users | `GET /users/me` | ⚠️ student-only | A5 |
| Users | `PUT /users/profile` | ⚠️ student-only | A5 |
| Users | `GET /users/me/linking-code` | ✅ | — |
| Users | `DELETE /users/me` | ✅ | — |
| Curriculum | `GET /subjects` | ✅ | — |
| Curriculum | `GET /subjects/{id}/units` | ✅ | — |
| Lessons | `GET /lessons/{id}` | ✅ | — |
| Lessons | `PATCH /lessons/{id}/progress` | ✅ | B2 |
| Lessons | `GET /lessons/{id}/summary` | ❌ | C3, D6 |
| Glossary | `GET /glossary?search=&lessonId=` | ⚠️ no `lessonId` | C4 |
| Glossary | `GET /glossary/{id}` | ❌ | C4 |
| Exercises | `GET /exercises/{id}` | ⚠️ no status or hints | B1, B5 |
| Code | `POST /code/run` | ✅ | — |
| Code | `GET /code/languages` | ⚠️ hardcoded | A6 |
| Exercises | `POST /exercises/{id}/submit` | ✅ | B1, B2 |
| Exercises | `GET /exercises/{id}/submissions` | ❌ | C1 |
| Exercises | `POST /exercises/{id}/hints` | ⚠️ not AI | B5, D3 |
| Exercises | `GET /exercises/{id}/solution` | ✅ extra | — |
| Quizzes | `GET /quizzes?lessonId=&unitId=` | ❌ | C5 |
| Quizzes | `GET /quizzes/{id}` | ✅ | — |
| Quizzes | `POST /quizzes/{id}/attempts` | ⚠️ `/start` | C5 |
| Quizzes | `PUT .../attempts/{id}/answers` | ❌ | C6 |
| Quizzes | `POST .../attempts/{id}/submit` | ✅ policy ⚠️ | B3 |
| Quizzes | `GET .../attempts/{id}` | ✅ | — |
| Mock exams | `GET /mock-exams` | ✅ | — |
| Mock exams | `GET /mock-exams/{id}` | ❌ | C7 |
| Mock exams | `POST /mock-exams/{id}/attempts` | ⚠️ `/start` | C7 |
| Mock exams | `POST .../attempts/{id}/submit` | ✅ | B3 |
| Mock exams | `GET .../attempts/{id}` | ✅ | — |
| Progress | `GET /progress/overview` | ⚠️ `/summary` | C14 |
| Progress | `GET /progress/weak-topics` | ✅ | B3 |
| Progress | `GET /recommendations` | ❌ | C9, D1 |
| AI | `POST /ai/tutor` | ⚠️ contract depth | D2 |
| AI | `GET /ai/tutor/history` | ❌ | C8 |
| AI | `GET .../submissions/{id}/review` | ❌ | C2, D4 |
| Gamification | `GET /gamification/me` | ❌ | C10 |
| Gamification | `GET /gamification/points-history` | ⚠️ `/points` | C10 |
| Gamification | `GET /gamification/badges` | ✅ | — |
| Gamification | `GET /gamification/leaderboard?board=` | ⚠️ `type`, no own rank | B8, C10 |
| Community | `GET /community/posts` | ✅ | — |
| Community | `POST /community/posts` | ✅ | — |
| Community | `GET /community/posts/{id}` | ❌ | C11 |
| Community | `POST /community/posts/{id}/answers` | ✅ | — |
| Community | `DELETE /community/posts/{id}` | ✅ admin route | — |
| Community | `DELETE /community/answers/{id}` | ❌ | C12 |
| Parent | `GET /parent/students` | ✅ | — |
| Parent | `GET /parent/students/{id}/dashboard` | ⚠️ `/progress` | C15 |
| Admin | `GET /admin/users` | ✅ no role filter | A6, E14 |
| Admin | `POST /admin/users/{id}/suspend`, `.../ban`, `.../reactivate` | ⚠️ single PATCH | E14 |
| Admin | `POST /admin/users/{id}/promote-reviewer` | ❌ | E14 |
| Admin | `POST /admin/reviewers` | ❌ | E14 |
| Admin | `GET /admin/content/{type}` | ❌ | E5 |
| Admin | `POST /admin/content/{type}` | ❌ | E6 |
| Admin | `PUT /admin/content/{type}/{id}` | ❌ | E7 |
| Admin | `POST /admin/revisions/{id}/submit` | ❌ | E10 |
| Admin | `PUT /admin/revisions/{id}` | ❌ | E12 |
| Admin | `DELETE /admin/content/{type}/{id}` | ❌ | E8 |
| Admin | `POST /admin/content/{type}/{id}/restore` | ❌ | E9 |
| Admin | `GET /admin/audit-log` | ❌ | E13 |
| Admin | `POST /admin/ai/generate-questions` | ✅ null revision ⚠️ | D5, E11 |
| Review | `GET /review/revisions?status=pending` | ✅ | — |
| Review | `GET /review/revisions/{id}` | ⚠️ no diff | E11 |
| Review | `POST /review/revisions/{id}/approve` | ⚠️ three types only | E11 |
| Review | `POST /review/revisions/{id}/request-changes` | ⚠️ `/reject` | E12 |
| Search | `GET /search?q=` (FR-SRCH-001) | ❌ | C13 |

**Cross-cutting rules:** ownership mismatch returns 404; unpublished or soft-deleted content returns `CONTENT_NOT_PUBLISHED` or 404; pagination caps come from A6; the correlation header is always present; route aliases keep old paths working.

---

## 8. Requirements traceability matrix

Status: **Done** · **Partial** · **Missing** · **FE** (frontend-owned) · **N/A** (external service) · **Deferred**.

### 8.1 Functional requirements

| ID | Requirement | Status | Task(s) |
|---|---|---|---|
| FR-AUTH-001 | Student/parent registration | Partial | A4 |
| FR-AUTH-002 | Auth and session establishment | Partial | A4 |
| FR-AUTH-003 | Logout and session revocation | Done | — |
| FR-AUTH-004 | Profile management (leaderboard default true) | Partial | A4, A5, B8 |
| FR-AUTH-005 | Role identification and RBAC | Done | G2 |
| FR-AUTH-006 | Password reset | Done | A4 (change-password) |
| FR-CURR-001 | Curriculum structure | Done | — |
| FR-CURR-002 | Lesson navigation | Done | — |
| FR-CURR-003 | Progress visualization | Done | — |
| FR-CURR-004 | Textbook and syllabus alignment | Missing | A2, H2 |
| FR-LESS-001 | Multimodal lesson content | Partial (FE render) | C3 |
| FR-LESS-002 | Video embeds | Done | — |
| FR-LESS-003 | Lesson progress tracking | Done | — |
| FR-LESS-004 | Manual completion and 10 points | Done | B9 |
| FR-LESS-005 | Exercise-gated completion (Solved or Attempted) | Partial | B1, B2 |
| FR-GLOS-001 | In-lesson glossary | Done | — |
| FR-GLOS-002 | Bilingual definitions | Done | — |
| FR-GLOS-003 | Searchable glossary | Partial | C4 |
| FR-CODE-001 | In-browser editor | FE | — |
| FR-CODE-002 | Starter code and reset | Partial (FE reset) | — |
| FR-CODE-003 | Code execution and output | Done | F1 |
| FR-CODE-004 | Multi-language extensibility | Partial | F5, C |
| FR-EXER-001 | Problem and specification display | Partial | B1 |
| FR-EXER-002 | Automated test evaluation | Done | — |
| FR-EXER-003 | Five-submission and status behaviour | Partial | B1 |
| FR-EXER-004 | Solution unlock | Done | — |
| FR-EXER-005 | Two progressive hints | Partial | B5, D3 |
| FR-EXER-006 | Exercise points | Done | B9 |
| FR-ASMT-001 | Post-lesson quizzes | Done | — |
| FR-ASMT-002 | Timed mock exams | Done | B6 |
| FR-ASMT-003 | Three-attempt quota | Done | — |
| FR-ASMT-004 | Score policy | Partial | B3 |
| FR-ASMT-005 | Assessment points (5 per correct, once) | Partial | B3, B9 |
| FR-ASMT-006 | Diagnostic explanations | Done | — |
| FR-ASMT-007 | Weak-topic computation | Partial | B3, D1 |
| FR-PROG-001 | Progress aggregation | Done | C14 |
| FR-PROG-002 | Analytics dashboard | Partial | C10, C14 |
| FR-AI-001 | Socratic tutor | Partial | D2 |
| FR-AI-002 | Source citations | Partial | D2 |
| FR-AI-003 | Adaptive explanations | Partial | D2 |
| FR-AI-004 | AI code review | Partial | B4, C2, D4 |
| FR-AI-005 | Learning recommendations | Missing | D1 |
| FR-AI-006 | AI question generator | Partial | D5, E11 |
| FR-GAME-001 | Points ledger | Done | B9 |
| FR-GAME-002 | Badge progression | Done | — |
| FR-GAME-003 | Cairo streak | Done | — |
| FR-GAME-004 | Dual leaderboards (opt-out) | Partial | C10, B8 |
| FR-COMM-001 | Lesson Q&A | Done | — |
| FR-COMM-002 | Best answer | Done | — |
| FR-COMM-003 | Admin moderation | Partial | C12 |
| FR-COMM-004 | Inter-school challenges | Deferred (`DEF-3`) | — |
| FR-PRNT-001 | Parent linking | Done | B7 |
| FR-PRNT-002 | Read-only parent portal | Partial | C15 |
| FR-SRCH-001 | Unified search | Missing | C13 |

### 8.2 Non-functional requirements

| ID | Requirement | Status | Task(s) |
|---|---|---|---|
| NFR-USAB-001 | Beginner-friendly UX | FE | — |
| NFR-PERF-001 | Page load target | FE | — |
| NFR-PERF-002 | API latency target | Partial | F5, G5 |
| NFR-PERF-003 | AI latency target and fallback | Partial | F1, D2 |
| NFR-RELI-001 | Data and progress integrity | Partial | F4, G2 |
| NFR-RELI-002 | Fault-tolerant degradation | Partial | F1 |
| NFR-SECU-001 | Cryptographic auth | Done | F3 |
| NFR-SECU-002 | RBAC and isolation | Partial | A5, G2 |
| NFR-SECU-003 | Minor privacy and minimization | Done | A4 (gender) |
| NFR-SECU-004 | Sandbox security | Done | F3 evidence |
| NFR-SECU-005 | AI prompt-injection defense | N/A (AI service) | A9 contract |
| NFR-SCAL-001 | Stateless scaling | Done | — |
| NFR-MAINT-001 | Modularity and versioning | Partial | A, F, E |
| NFR-ACCS-001 | RTL Arabic | FE | — |
| NFR-ACCS-002 | WCAG 2.1 AA | FE | — |

---

## 9. Database and migration plan

Order matters. Do not add new migrations before A1.

1. **A1** — consolidate migration history; one snapshot.
2. **A2** — `AlignSchemaWithSpecV4`: lesson `textbook_reference` and `estimated_duration`, exercise `difficulty`, question `textbook_reference`, resource `caption → title`, soft-delete `deleted_at` and `deleted_by`, content revision column renames plus `revision_number`, and indexes.
3. **A8** — `MakeContentRevisionContentIdNullable`: `content_id uuid NULL`, backfill `Guid.Empty → NULL`.
4. **A7** — `AddIdempotencyKeys`: request-key table and unique `(scope, key)`.
5. **B5** — `AddHintConsumptions`: table plus partial unique index.
6. **B3** — `AddQuizCountedScore` only if the counted score is not already stored. Reconcile the existing dirty quiz migration instead of duplicating it.
7. **B8** — `FixLeaderboardDefault`: database default `true`; no forced flip of existing opt-outs.
8. **B7** — `AddParentLinkingRevocation`: nullable `expires_at` and `revoked_at`, partial unique index on active codes, **no expiry backfill**.
9. **E11** — `AddContentReindexQueue`: dedicated queue table for the re-index marker.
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

- AI Service team implements the `/internal/*` endpoints against the A9 contract.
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
- The AI contract is fixed; tutor, hints, code review, recommendations, question generation, and lesson summary work with fakes and deterministic fallbacks.
- Resilience, rate limiting, security hardening, reliability, performance, and observability meet their NFR targets.
- CI is green on a clean clone; the concurrency suite passes; core business logic coverage is at least 80%.
- OpenAPI, the schema artifact, and the traceability matrix are current.
- The deployed API and runner are healthy; load and pilot evidence is recorded.
- Google OAuth, Secondary 2 content, and inter-school challenges remain deferred and are not falsely marked complete.

---

## 14. Master task checklist

Execution tasks are listed first; deferred items follow at the end.

- [ ] **A1** — Consolidate migration history
- [ ] **A2** — Align schema with §14.4 and the content tables
- [ ] **A3** — RFC 7807 error contract
- [ ] **A4** — Auth contract and missing flows
- [ ] **A5** — Profile access for all roles and leaderboard preference
- [ ] **A6** — API conventions pass
- [ ] **A7** — Idempotency keys for write paths
- [ ] **A8** — Content revision identity: nullable `content_id`
- [ ] **A9** — AI tutor/recommendations contract and mock
- [ ] **B1** — Exercise terminal states and `Attempted`
- [ ] **B2** — Lesson completion per §9.1
- [ ] **B3** — Quiz score policy and points
- [ ] **B4** — AI review trigger only on correct submission
- [ ] **B5** — Progressive hints: AI, authored fallback, maximum 2
- [ ] **B6** — Attempt expiry consistency
- [ ] **B7** — Parent linking rules
- [ ] **B8** — Leaderboard default: participate, opt out
- [ ] **B9** — Points invariants audit
- [ ] **C1** — Submission history
- [ ] **C2** — Submission review state
- [ ] **C3** — Lesson summary
- [ ] **C4** — Glossary detail and search
- [ ] **C5** — Quiz list and quota
- [ ] **C6** — Save quiz answers
- [ ] **C7** — Mock exam detail
- [ ] **D1** — Recommendation pipeline
- [ ] **D2** — Tutor contract depth
- [ ] **D3** — Hint AI integration
- [ ] **C8** — Tutor history
- [ ] **C9** — Recommendations endpoint
- [ ] **C10** — Gamification dashboard
- [ ] **C11** — Community post detail
- [ ] **C12** — Community answer moderation
- [ ] **C13** — Unified search
- [ ] **C14** — Progress overview
- [ ] **C15** — Parent dashboard alias
- [ ] **E1** — Content type registry and lesson descriptor
- [ ] **E2** — Descriptors: subjects, units, glossary
- [ ] **E3** — Descriptors: resources, summaries, questions
- [ ] **E4** — Descriptors: exercises, quizzes, mock exams
- [ ] **E5** — Admin content read
- [ ] **E6** — Admin content create
- [ ] **E7** — Admin content update
- [ ] **E8** — Admin content soft delete
- [ ] **E9** — Admin content restore
- [ ] **E10** — Revision numbering and submit
- [ ] **E11** — Review pipeline completion for all types
- [ ] **E12** — Request-changes and resubmit
- [ ] **E13** — Audit log read
- [ ] **E14** — Reviewer administration
- [ ] **E15** — Admin transactionality and concurrency
- [ ] **E16** — Admin surface regression matrix
- [ ] **D4** — AI code review retrieval
- [ ] **D5** — AI question generator hardening
- [ ] **D6** — Lesson summary and step-by-step solver
- [ ] **F1** — HTTP resilience for AI and runner
- [ ] **F2** — Rate limiting
- [ ] **F3** — Security hardening
- [ ] **F4** — Reliability
- [ ] **F5** — Performance
- [ ] **F6** — Observability
- [ ] **G1** — CI workflow
- [ ] **G2** — Concurrency suite
- [ ] **G3** — Coverage-gap closure
- [ ] **G4** — OpenAPI and traceability sync
- [ ] **G5** — Load profile and evidence
- [ ] **H2** — Textbook references support
- [ ] **H3** — Render deployment
- [ ] **H5** — Demo database hygiene
- [ ] **H6** — Schema artifact
- [ ] **H4** — Post-deployment load and pilot verification

- [ ] **DEF-1** — Google OAuth (deferred)
- [ ] **DEF-2** — Secondary 2 curriculum content (deferred)
- [ ] **DEF-3** — Inter-school challenges (deferred)









