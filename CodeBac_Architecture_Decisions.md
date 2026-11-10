# CodeBac — Architecture Decision Records (ADR)
> **Document Identifier:** `CB-ADR-PHASE1-V2.3`  
> **Target Framework:** ASP.NET Core Web API (C# .NET 10) · PostgreSQL 16 (Neon / Local) · EF Core  
> **Scope:** Phase 1: MVP Core Delivery (Sprints 2 to 6)  
> **Status:** RATIFIED ARCHITECTURAL STANDARDS (WITH EXPLICIT PENDING STAKEHOLDER DECISIONS)

---

## 📜 Revision History
| Version | Date | Author | Summary of Changes |
| :---: | :---: | :---: | :--- |
| **V1.0** | 2026-11-10 | Solo Backend Architect | Initial architecture decisions covering clean architecture, RFC 7807, and basic service boundaries. |
| **V2.0** | 2026-11-10 | Senior Backend Architect | Refined non-blocking transactions, decoupled code runner proxy, and added RFC 7807 error catalog. |
| **V2.1** | 2026-11-10 | Senior Backend Architect | Added advisory locks, partial unique indexes for attempt quotas, and PostgreSQL `pg_trgm` GIN indexes. |
| **V2.2** | 2026-11-10 | Senior Backend Architect | Added execution leases (LeaseToken/LeaseUntil) for submissions and AI workers; defined persisted quiz snapshots; added durable hint reservations; formalized atomic quiz submissions and expiration commits; unified runner `executionStatus` JSON contract. |
| **V2.3** | 2026-11-10 | Senior Backend Architect | Completely specified submission lease lifecycle with heartbeat renewal (6s interval / 15s lease duration); finalized full quiz snapshot schema including quiz-level ScorePolicy and grading metadata; implemented durable hint reservation with Idempotency-Key and nullable consumed_at; formalized 4-tier finalization idempotency and atomic quiz submissions; established canonical runner response contract with concrete JSON payloads. |

---

## 📑 Table of Decisions

1. [ADR-001: Direct DbContext Usage in Application Services (Elimination of Generic Repositories)](#adr-001-direct-dbcontext-usage-in-application-services)
2. [ADR-002: Submission Execution Leases, Heartbeat Renewal & Finalization Idempotency](#adr-002-submission-execution-leases-heartbeat-renewal--finalization-idempotency)
3. [ADR-003: PostgreSQL Advisory Locks, Partial Unique Indexes & Atomic Points Idempotency](#adr-003-postgresql-advisory-locks-partial-unique-indexes--atomic-points-idempotency)
4. [ADR-004: Lesson Completion Criteria & Mastery-Based Points Allocation (Pending Stakeholder Sign-Off)](#adr-004-lesson-completion-criteria--mastery-based-points-allocation)
5. [ADR-005: Fully Immutable Persisted Quiz Snapshots & Atomic Submission with Durable Expiration](#adr-005-fully-immutable-persisted-quiz-snapshots--atomic-submission-with-durable-expiration)
6. [ADR-006: Durable Hint Reservations (`STUDENT_HINT_CONSUMPTIONS`), Idempotency Keys & Zero-Tx AI Calls](#adr-006-durable-hint-reservations-student_hint_consumptions-idempotency-keys--zero-tx-ai-calls)
7. [ADR-007: Runner Sandbox Isolation, Dual-Timeout Hierarchy & Canonical Contract](#adr-007-runner-sandbox-isolation-dual-timeout-hierarchy--canonical-contract)
8. [ADR-008: Multi-Instance Durable AI Background Processing (`SKIP LOCKED` & Worker Leases)](#adr-008-multi-instance-durable-ai-background-processing-skip-locked--worker-leases)
9. [ADR-009: PostgreSQL pg_trgm GIN Indexing for Substring Search & Strict Pagination Validation](#adr-009-postgresql-pg_trgm-gin-indexing-for-substring-search--strict-pagination-validation)
10. [ADR-010: Configuration Security, Multi-Stage Health Checks & Cairo Timezone Boundaries](#adr-010-configuration-security-multi-stage-health-checks--cairo-timezone-boundaries)

---

### ADR-001: Direct DbContext Usage in Application Services

#### Context
Clean Architecture often introduces abstractions like `IRepository<T>` and `IUnitOfWork`. In a solo engineering environment with 37 relational tables, creating generic repositories duplicates Entity Framework Core's native features. `DbContext` is already an implementation of the Repository and Unit of Work patterns. Generic abstractions obscure advanced PostgreSQL features (e.g., `AsNoTracking()`, composite key querying, raw SQL batch updates, advisory locks, and execution isolation levels).

#### Decision
Application services will directly inject `CodeBacDbContext`. Generic repository and generic Unit of Work abstractions are strictly prohibited. Business operations requiring multiple entity modifications will manage transactions directly via EF Core's `IDbContextTransaction`.

#### Reasoning
- Cuts data-access boilerplate code by ~50%.
- Allows full utilization of LINQ projections (`.Select()`), compiling down to lean SQL joins without entity overhead.
- Simplifies explicit transaction boundaries (`BeginTransactionAsync`) required for ACID quota enforcements.

#### Consequences
- Application services are coupled to EF Core (an intentional, approved trade-off for a solo graduation project).
- Unit testing application services will utilize an in-memory SQLite provider or Testcontainers PostgreSQL rather than mocked generic repositories.

---

### ADR-002: Submission Execution Leases, Heartbeat Renewal & Finalization Idempotency

#### Context
1. **Long-Running Multi-Test Submissions:** Submissions with multiple test cases can exceed a static 30-second lease even under normal operating conditions. Without lease renewal, the background recovery worker prematurely reclaims active executions, causing false orphan recoveries.
2. **Finalization Races & Idempotency Collisions:** When Stage 3 completes, duplicate requests (e.g. client network retries) must not be rejected as lease expirations if they were already finalized. Conversely, stale executions whose lease expired must never overwrite a recovered submission or double-allocate attempt quotas.
3. **Transport vs. Student Timeouts:** Network or runner transport cancellations must never consume student quota.

#### Decision
1. **Database Schema on `EXERCISE_SUBMISSIONS`:**
   - `submission_id UUID NOT NULL PRIMARY KEY`
   - `student_id UUID NOT NULL`
   - `exercise_id UUID NOT NULL`
   - `submitted_code TEXT NOT NULL`
   - `status TEXT NOT NULL CHECK (status IN ('Pending', 'Completed', 'TimedOut', 'Failed', 'ExecutionError'))`
   - `attempt_number INT NULL CHECK (attempt_number BETWEEN 1 AND 5)`
   - `is_correct BOOLEAN NOT NULL DEFAULT FALSE`
   - `ai_feedback TEXT NULL`
   - `lease_token UUID NULL`
   - `lease_until TIMESTAMPTZ NULL`
   - `lease_heartbeat_at TIMESTAMPTZ NULL`
   - `submitted_at TIMESTAMPTZ NOT NULL`
   - **Constraints & Indexes:**
     - Partial Unique Index:
       ```sql
       CREATE UNIQUE INDEX "UX_EXERCISE_SUBMISSIONS_student_exercise_attempt" 
       ON "EXERCISE_SUBMISSIONS" (student_id, exercise_id, attempt_number) 
       WHERE attempt_number IS NOT NULL;
       ```
     - Recovery Index:
       ```sql
       CREATE INDEX "IX_EXERCISE_SUBMISSIONS_recovery" 
       ON "EXERCISE_SUBMISSIONS" (status, lease_until) 
       WHERE status = 'Pending';
       ```

2. **Stage 1: Lease Acquisition Transaction ($< 5\text{ ms}$):**
   - Acquire transaction advisory lock: `SELECT pg_advisory_xact_lock(hashtext('sub:' || @studentId || ':' || @exerciseId));`.
   - Calculate quota: `consumedCount = COUNT(*) WHERE attempt_number IS NOT NULL` + `activeReservations = COUNT(*) WHERE status = 'Pending' AND lease_until > NOW()`.
   - If `consumedCount + activeReservations >= 5` $\rightarrow$ throw `ProblemDetailsException(409, "SUBMISSION_LIMIT_REACHED", "Maximum 5 submissions reached.")`.
   - Generate `leaseToken = Guid.NewGuid()`. Set initial lease duration to **15 seconds** (`lease_until = NOW() + INTERVAL '15 seconds'`).
   - Insert placeholder row with `status = 'Pending'`, `attempt_number = NULL`, `lease_token = leaseToken`, `lease_until = leaseUntil`, `lease_heartbeat_at = NOW()`. Commit transaction immediately.

3. **Stage 2: Heartbeat Renewal Mechanism:**
   - The backend service executes code test cases. To accommodate multi-test suites without risk of false recovery, a background heartbeat renews the lease **every 6 seconds** while execution is active.
   - Concrete Parameters:
     - **Sandbox Container Limit:** 5.0 seconds per test case.
     - **HTTP Client Transport Deadline:** 8.0 seconds per test case.
     - **Heartbeat Interval:** 6.0 seconds.
     - **Lease Expiration Extension:** 15.0 seconds from heartbeat time (providing a 9-second safety margin over the 6-second heartbeat interval).
   - Atomic Renewal Query:
     ```sql
     UPDATE "EXERCISE_SUBMISSIONS"
     SET lease_until = NOW() + INTERVAL '15 seconds',
         lease_heartbeat_at = NOW()
     WHERE submission_id = @submissionId
       AND lease_token = @leaseToken
       AND status = 'Pending'
       AND lease_until > NOW();
     ```
   - If `rowsAffected == 0`, lease ownership was lost (reclaimed by recovery worker). The service immediately aborts execution and discards the runner result.

4. **Stage 3: Finalization Idempotency Model:**
   Acquire advisory lock: `SELECT pg_advisory_xact_lock(hashtext('sub:' || @studentId || ':' || @exerciseId));`.
   Load submission by `submissionId`. Apply the **4-Tier Finalization State Machine**:
   - **Tier A (First Finalization — Valid Lease):**
     `submission.Status == 'Pending' && submission.LeaseToken == leaseToken && submission.LeaseUntil >= DateTime.UtcNow`.
     Count consumed attempts: `priorConsumed = COUNT(*) WHERE attempt_number IS NOT NULL AND submission_id != @submissionId`.
     - If `priorConsumed >= 5`: (Tier D conflict) Set `status = 'ExecutionError'`, `attempt_number = NULL`, clear lease fields, commit transaction, throw `ProblemDetailsException(409, "SUBMISSION_LIMIT_REACHED", "The 5-attempt limit was reached by a concurrent submission.")`.
     - Else: Assign `attempt_number = priorConsumed + 1`, clear lease fields (`lease_token = NULL`, `lease_until = NULL`, `lease_heartbeat_at = NULL`), set `status = executionStatus` (`Completed` or `TimedOut`), commit transaction, return `200 OK (SubmissionResultDto)`.
   - **Tier B (Duplicate Finalization — Idempotent Retry):**
     `submission.Status != 'Pending'`. The submission was already finalized on a previous attempt (e.g. client retried request after network dropped before receiving 200).
     Return the existing persisted `SubmissionResultDto` with `200 OK`. Do NOT modify quota, do NOT award points again.
   - **Tier C (Stale Execution — Lease Reclaimed):**
     `submission.Status == 'ExecutionError' || submission.LeaseToken != leaseToken`.
     The lease expired and was reclaimed by orphan recovery. Reject execution: throw `ProblemDetailsException(409, "SUBMISSION_LEASE_EXPIRED", "The execution lease expired and was reclaimed by orphan recovery.")`.
   - **Tier D (Quota Conflict):**
     If while code was executing, another submission finalized attempt 5. Handled under Tier A above.

5. **Multi-Instance Safe Orphan Recovery:**
   - Runs periodically every 10 seconds.
   - Claims expired submissions using PostgreSQL `SKIP LOCKED`:
     ```sql
     SELECT submission_id, student_id, exercise_id
     FROM "EXERCISE_SUBMISSIONS"
     WHERE status = 'Pending' AND lease_until < NOW()
     ORDER BY lease_until ASC
     LIMIT 10
     FOR UPDATE SKIP LOCKED;
     ```
   - For each claimed row:
     1. Open transaction.
     2. Acquire advisory lock: `SELECT pg_advisory_xact_lock(hashtext('sub:' || student_id || ':' || exercise_id));`.
     3. Re-verify `status = 'Pending' AND lease_until < NOW()`.
     4. Update: `status = 'ExecutionError'`, `attempt_number = NULL`, `lease_token = NULL`, `lease_until = NULL`, `ai_feedback = NULL`.
     5. Commit transaction. Quota is 100% refunded. Stale workers are guaranteed to fail Tier A/B checks.

#### Reasoning
Guarantees multi-test execution reliability, eliminates premature orphan recovery, prevents duplicate finalization errors, and ensures absolute quota precision.

---

### ADR-003: PostgreSQL Advisory Locks, Partial Unique Indexes & Atomic Points Idempotency

#### Context
Application-level check-then-act logic (`if (!exists) { insert; totalPoints += 20; }`) is subject to Time-of-Check to Time-of-Use (TOCTOU) race conditions. Two concurrent requests can both read `!exists`, both insert points, or cause duplicate points accumulation.

#### Decision
1. **Advisory Lock Serialization:**
   Both Stage 1 (Reservation) and Stage 3 (Finalization) of exercise submissions, as well as quiz starts, quiz submissions, and hint allocations, acquire transaction-scoped advisory locks:
   - Submission Stage 1 & 3: `SELECT pg_advisory_xact_lock(hashtext('sub:' || @studentId || ':' || @exerciseId));`
   - Quiz Start: `SELECT pg_advisory_xact_lock(hashtext('quiz:' || @studentId || ':' || @quizId));`
   - Quiz Submission: `SELECT pg_advisory_xact_lock(hashtext('quiz_sub:' || @attemptId));`
   - Hint Reservation: `SELECT pg_advisory_xact_lock(hashtext('hint:' || @studentId || ':' || @exerciseId));`
2. **Partial Unique Index on Consumed Attempts:**
   ```sql
   CREATE UNIQUE INDEX "UX_EXERCISE_SUBMISSIONS_student_exercise_attempt" 
   ON "EXERCISE_SUBMISSIONS" (student_id, exercise_id, attempt_number) 
   WHERE attempt_number IS NOT NULL;
   ```
3. **Atomic Points Insertion (`INSERT ... ON CONFLICT DO NOTHING`):**
   ```csharp
   var rowsInserted = await _db.Database.ExecuteSqlRawAsync(@"
       INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
       VALUES ({0}, {1}, {2}, {3}, {4})
       ON CONFLICT (student_id, reason) DO NOTHING;",
       Guid.NewGuid(), studentId, pointsToAward, reason, DateTime.UtcNow);

   if (rowsInserted > 0)
   {
       await _db.Database.ExecuteSqlRawAsync(@"
           UPDATE ""STUDENT_PROFILES""
           SET total_points = total_points + {0}
           WHERE student_id = {1};",
           pointsToAward, studentId);
   }
   ```
4. **Storage Engine Unique Constraint:**
   ```sql
   CREATE UNIQUE INDEX "UX_POINTS_TRANSACTIONS_student_reason" 
   ON "POINTS_TRANSACTIONS" (student_id, reason);
   ```

#### Reasoning
Guarantees strict atomicity and idempotency. If a duplicate request occurs, `ON CONFLICT DO NOTHING` yields `rowsInserted = 0`, ensuring `STUDENT_PROFILES.total_points` is NEVER incremented twice.

---

### ADR-004: Lesson Completion Criteria & Mastery-Based Points Allocation

#### Context
The draft plan ambiguously stated that a lesson could be marked `completed` if all exercises are either `Solved` OR `Attempted` (5 failed attempts). In an educational platform, awarding full lesson completion (+10 points) to a student who failed all 5 attempts on every exercise compromises academic integrity and gamification balance.

#### Decision
* **Status:** `[PENDING STAKEHOLDER DECISION]` (Documented in `CodeBac_Open_Questions.md` — Q1).
* **Architect Recommendation (Option A):**
  1. A lesson with coding exercises is marked `completed` **only when ALL exercises in that lesson have achieved `Solved` status (`is_correct == true`)**.
  2. If a student exhausts 5 attempts without a correct submission on an exercise, that exercise enters state `Attempted` (unlocking the reference solution for self-study). However, the parent lesson status remains `in_progress`.
  3. The 10 lesson completion points (`POINTS_TRANSACTIONS` with reason `"lesson:{lessonId}"`) are awarded **only once** upon full lesson completion. Exhausted failed attempts NEVER grant completion points.
  4. Lessons containing zero exercises can be manually marked `completed` via `PATCH /api/v1/lessons/{id}/progress`, awarding 10 points once. Calling this endpoint on a lesson with exercises strictly returns **`409 Conflict` (`EXERCISES_REQUIRED`)**.

#### Reasoning
Preserves pedagogical rigor and prevents points farming by submitting broken code 5 times per exercise.

---

### ADR-005: Fully Immutable Persisted Quiz Snapshots & Atomic Submission with Durable Expiration

#### Context
1. In-flight quiz attempts must be completely immune to instructor content edits. If an instructor edits, deletes, or adds questions or modifies the `ScorePolicy` on the parent `QUIZZES` table while a student has an attempt open, reading from mutable tables corrupts grading, duration calculations, or score policies.
2. Concurrent submissions for the same quiz attempt must be serialized.
3. Expiration detection must commit to PostgreSQL before returning an HTTP 409 response.

#### Decision
1. **Complete Snapshot Schema (`QUIZ_ATTEMPTS.snapshot_data`):**
   When `POST /api/v1/quizzes/{id}/start` is called, an immutable JSON snapshot is generated and persisted into `QUIZ_ATTEMPTS.snapshot_data` (`jsonb`):
   ```json
   {
     "quiz": {
       "quizId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
       "quizVersion": 1,
       "title": "Introduction to Python Control Structures",
       "durationMinutes": 30,
       "gracePeriodMinutes": 5,
       "scorePolicy": "highest",
       "maximumScore": 100.0
     },
     "questions": [
       {
         "questionId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
         "questionText": "What is the output of range(3)?",
         "questionType": "multiple_choice",
         "questionOrder": 1,
         "points": 10.0,
         "correctOptionId": "d3b07384-d113-40e1-a083-d3a950489cf3",
         "explanation": "range(3) produces numbers 0, 1, and 2.",
         "options": [
           { "optionId": "d3b07384-d113-40e1-a083-d3a950489cf3", "optionText": "[0, 1, 2]", "optionOrder": 1 },
           { "optionId": "8a329d67-6a1e-450f-a392-5819e917d84f", "optionText": "[1, 2, 3]", "optionOrder": 2 }
         ]
       }
     ]
   }
   ```
2. **Snapshot Invariance & Security:**
   - **Student Protection:** Outbound `GET /quizzes/{id}/attempts/{attemptId}` serializes from `snapshot_data`, stripping `correctOptionId` and `explanation`.
   - **Self-Contained Grading:** `POST /quizzes/{id}/attempts/{attemptId}/submit` grades submitted answers exclusively using `snapshot_data.questions[].correctOptionId` and computes official score using `snapshot_data.quiz.scorePolicy`. Source tables (`QUIZZES`, `QUESTIONS`, `ANSWER_OPTIONS`) are never queried during grading.
3. **Atomic Quiz Submission Flow:**
   - Acquire advisory lock: `SELECT pg_advisory_xact_lock(hashtext('quiz_sub:' || @attemptId));`.
   - Load attempt inside transaction: verify `attempt.StudentId == currentUserId` (404 if mismatched).
   - Check duplicate submission: if `attempt.SubmittedAt != null || attempt.Status == 'Submitted'`, return `200 OK` with existing stored `QuizResultDto` (idempotent duplicate handling).
   - Check expiration: calculate deadline using `attempt.StartedAt.AddMinutes(snapshot.quiz.durationMinutes + snapshot.quiz.gracePeriodMinutes)`.
     If expired: update `attempt.Status = 'Expired'`, `attempt.SubmittedAt = DateTime.UtcNow`, `attempt.Score = 0`, commit transaction, then return `409 Conflict` (`ATTEMPT_EXPIRED`). Expired attempts consume attempt quota ($N \in \{1, 2, 3\}$).
   - Validate answers: reject duplicate question answers in payload. Validate every `questionId` and `selectedOptionId` exists in `snapshot_data` (foreign options throw `400 INVALID_ANSWER_OPTION`).
   - Insert rows into `QUIZ_ANSWERS` (protected by constraint `UNIQUE (attempt_id, question_id)`).
   - Calculate score and award points atomically via `INSERT ... ON CONFLICT DO NOTHING`.
   - Set `attempt.Status = 'Submitted'`, `attempt.SubmittedAt = DateTime.UtcNow`, `attempt.Score = calculatedScore`. Commit transaction.

#### Reasoning
Achieves complete mathematical and pedagogical immutability, prevents cheating via live question changes, ensures idempotent duplicate submission handling, and durably persists expiration states.

---

### ADR-006: Durable Hint Reservations (`STUDENT_HINT_CONSUMPTIONS`), Idempotency Keys & Zero-Tx AI Calls

#### Context
Schema V3 lacks a student hint consumption table. Overloading `AI_INTERACTIONS` conflates chat history with hint consumption. In V2.2, `consumed_at` was non-nullable, creating a constraint conflict for pending reservations. Furthermore, retrying a hint request without an idempotency key can consume multiple hint slots.

#### Decision
* **Status:** `[PENDING STAKEHOLDER DECISION]` (Documented in `CodeBac_Open_Questions.md` — Q2).
* **Architect Recommendation (Option A):**
  1. **Complete Database Schema for `STUDENT_HINT_CONSUMPTIONS`:**
     ```sql
     CREATE TABLE "STUDENT_HINT_CONSUMPTIONS" (
         consumption_id uuid NOT NULL PRIMARY KEY,
         student_id uuid NOT NULL,
         exercise_id uuid NOT NULL,
         hint_number integer NOT NULL CHECK (hint_number IN (1, 2)),
         status text NOT NULL CHECK (status IN ('Pending', 'Consumed', 'Refunded')),
         content text NULL,
         idempotency_key uuid NOT NULL,
         lease_token uuid NULL,
         lease_until timestamp with time zone NULL,
         created_at timestamp with time zone NOT NULL,
         consumed_at timestamp with time zone NULL,
         refunded_at timestamp with time zone NULL,
         CONSTRAINT "FK_STUDENT_HINT_CONSUMPTIONS_USERS" FOREIGN KEY (student_id) REFERENCES "USERS" (user_id) ON DELETE CASCADE,
         CONSTRAINT "FK_STUDENT_HINT_CONSUMPTIONS_EXERCISES" FOREIGN KEY (exercise_id) REFERENCES "EXERCISES" (exercise_id) ON DELETE CASCADE
     );

     -- Enforce maximum of one active/consumed record per hint number
     CREATE UNIQUE INDEX "UX_STUDENT_HINT_CONSUMPTIONS_hint_active" 
     ON "STUDENT_HINT_CONSUMPTIONS" (student_id, exercise_id, hint_number) 
     WHERE status IN ('Pending', 'Consumed');

     -- Enforce idempotency key uniqueness per student and exercise
     CREATE UNIQUE INDEX "UX_STUDENT_HINT_CONSUMPTIONS_idempotency" 
     ON "STUDENT_HINT_CONSUMPTIONS" (student_id, exercise_id, idempotency_key);

     -- Recovery index for expired pending reservations
     CREATE INDEX "IX_STUDENT_HINT_CONSUMPTIONS_recovery" 
     ON "STUDENT_HINT_CONSUMPTIONS" (status, lease_until) 
     WHERE status = 'Pending';
     ```
  2. **Nullable `consumed_at` Rule:** `consumed_at` is `NULL` during `Pending` and is set exclusively when `status` transitions to `Consumed`. `refunded_at` is set when transitioned to `Refunded`.
  3. **Idempotency Contract:**
     - Client sends header `Idempotency-Key: <UUID>`.
     - In Stage 1 under advisory lock `pg_advisory_xact_lock(hashtext('hint:' || student_id || ':' || exercise_id))`:
       Query existing record by `(student_id, exercise_id, idempotency_key)`:
       - If exists and `status == 'Consumed'`: return stored `{ hintNumber, content }` immediately with `200 OK`.
       - If exists and `status == 'Pending'`: return `{ status: "Pending", hintNumber, retryAfterMs: 1000 }` with `200 OK`.
       - If exists and `status == 'Refunded'`: the previous attempt failed; the client must supply a **new `Idempotency-Key`** to initiate a new reservation (duplicate call with refunded key returns `409 HINT_RESERVATION_REFUNDED`).
  4. **Durable Reservation Workflow:**
     - **Stage 1 (Reserve, Short DB Tx):**
       Acquire advisory lock. Count active hints: `COUNT(*) WHERE status IN ('Pending', 'Consumed')`. If $\ge 2 \rightarrow 409\text{ Conflict}$.
       Assign `hintNumber = count + 1`.
       Query authored `HINTS` table for `exercise_id` and `hintNumber`.
       - If authored hint exists: insert with `status = 'Consumed'`, `content = hint.Content`, `consumed_at = UtcNow`, commit tx, return content.
       - If dynamic AI needed: insert reservation with `status = 'Pending'`, `hint_number = hintNumber`, `idempotency_key = idempotencyKey`, `lease_token = Guid.NewGuid()`, `lease_until = UtcNow + 15s`, `consumed_at = NULL`. Commit tx (release locks).
     - **Stage 2 (AI Generation, Zero DB Locks):**
       Call FastAPI `/internal/v1/hint` passing prompt `$"HINT_REQUEST_{hintNumber}"` with 5.0s Polly timeout.
     - **Stage 3 (Finalize, Short DB Tx):**
       Acquire advisory lock. Load reservation: verify `status == 'Pending' && lease_token == requestLeaseToken && lease_until >= UtcNow`.
       - If AI succeeded: update `status = 'Consumed'`, `content = response.Content`, `consumed_at = UtcNow`, `lease_token = NULL`, commit.
       - If AI failed/timed out: update `status = 'Refunded'`, `refunded_at = UtcNow`, `lease_token = NULL`, commit. Quota is 100% refunded.
  5. **Orphan Recovery:**
     Worker periodically scans for reservations where `status = 'Pending' AND lease_until < NOW()`. Under advisory lock, updates them to `status = 'Refunded'`, `refunded_at = UtcNow`, `lease_token = NULL`.

#### Reasoning
Completely resolves nullability constraints, prevents duplicate hint consumption under retries, guarantees matching prompt hint numbers, and eliminates database connection pool exhaustion.

---

### ADR-007: Runner Sandbox Isolation, Dual-Timeout Hierarchy & Canonical Contract

#### Context
Arbitrary Python execution requires defense-in-depth against malicious code (infinite loops, memory exhaustion, network scanning, file exfiltration) and cheating via hidden test discovery. Using inconsistent property names (`status` vs `executionStatus`) causes serialization defects.

#### Decision
1. **Canonical Runner Response Contract:**
   The runner microservice and ASP.NET Core proxy communicate using the single canonical JSON property **`"executionStatus"`** (C# property `ExecutionStatus`):
   ```csharp
   public record RunResult(
       [property: JsonPropertyName("success")] bool Success,
       [property: JsonPropertyName("executionStatus")] string ExecutionStatus,
       [property: JsonPropertyName("exitCode")] int ExitCode,
       [property: JsonPropertyName("stdout")] string Stdout,
       [property: JsonPropertyName("stderr")] string Stderr,
       [property: JsonPropertyName("executionTimeMs")] long ExecutionTimeMs,
       [property: JsonPropertyName("errorDetails")] string? ErrorDetails = null
   );
   ```
2. **Canonical Contract Examples:**
   - **Case 1: Successful Execution:**
     ```json
     {
       "success": true,
       "executionStatus": "Success",
       "exitCode": 0,
       "stdout": "42\n",
       "stderr": "",
       "executionTimeMs": 85,
       "errorDetails": null
     }
     ```
   - **Case 2: Wrong Answer (Evaluated by Backend):**
     ```json
     {
       "success": true,
       "executionStatus": "Success",
       "exitCode": 0,
       "stdout": "41\n",
       "stderr": "",
       "executionTimeMs": 90,
       "errorDetails": null
     }
     ```
   - **Case 3: Student Time Limit Exceeded (5.0s Container Limit):**
     ```json
     {
       "success": false,
       "executionStatus": "TimeLimitExceeded",
       "exitCode": 124,
       "stdout": "",
       "stderr": "TimeLimitExceeded: Execution exceeded 5.0 seconds.",
       "executionTimeMs": 5000,
       "errorDetails": "Process terminated by SIGKILL."
     }
     ```
   - **Case 4: Compilation / Runtime Failure:**
     ```json
     {
       "success": false,
       "executionStatus": "RuntimeError",
       "exitCode": 1,
       "stdout": "",
       "stderr": "Traceback (most recent call last):\n  File \"solution.py\", line 2\n    print(x)\nNameError: name 'x' is not defined\n",
       "executionTimeMs": 60,
       "errorDetails": "ZeroDivisionError or NameError encountered."
     }
     ```
   - **Case 5: Infrastructure Transport Timeout (> 8.0s Client Deadline):**
     Represented in C# via `TaskCanceledException` mapped to:
     ```csharp
     new RunResult(false, "InfrastructureTimeout", -1, "", "HTTP transport deadline expired.", 8000, "Runner unreachable.");
     ```
3. **Dual-Timeout Hierarchy:**
   - **Container Sandbox Limit:** 5.0 seconds hard limit. Returns Case 3 HTTP 200 payload.
   - **HTTP Transport Timeout:** 8.0 seconds. Classified as infrastructure failure (`ExecutionError`, quota refunded).
4. **Sandbox Host Restrictions:**
   - CPU quota: 0.5 CPU core. Memory: 128 MB RAM (cgroup limit). Stdout/stderr truncated at 64 KB. Read-only filesystem, ephemeral `/tmp` tmpfs `noexec,nosuid,size=16m`. `--network none`.
5. **Hidden Test Confidentiality:**
   Hidden test inputs, expected outputs, and student outputs are never serialized in API responses or logs.

---

### ADR-008: Multi-Instance Durable AI Background Processing (`SKIP LOCKED` & Worker Leases)

#### Context
Generating AI feedback on student code takes 2–5 seconds. Invoking it synchronously increases submission response times. Using an in-memory Channel alone drops pending jobs if the server restarts or scales across multiple instances.

#### Decision
1. **Multi-Instance Durable Queue Pattern:**
   - In Stage 3 of submission, set `EXERCISE_SUBMISSIONS.ai_feedback = 'PENDING'`.
   - Background workers claim jobs using PostgreSQL `FOR UPDATE SKIP LOCKED` with worker execution leases:
     ```sql
     WITH cte AS (
         SELECT submission_id
         FROM "EXERCISE_SUBMISSIONS"
         WHERE (ai_feedback = 'PENDING' OR (ai_feedback = 'PROCESSING' AND ai_lease_until < NOW()))
           AND status = 'Completed'
           AND ai_retry_count < 3
         ORDER BY submitted_at ASC
         LIMIT 1
         FOR UPDATE SKIP LOCKED
     )
     UPDATE "EXERCISE_SUBMISSIONS" s
     SET ai_feedback = 'PROCESSING',
         ai_lease_token = @workerToken,
         ai_lease_until = NOW() + INTERVAL '30 seconds',
         ai_retry_count = s.ai_retry_count + 1
     FROM cte
     WHERE s.submission_id = cte.submission_id
     RETURNING s.submission_id, s.exercise_id, s.submitted_code;
     ```
2. **Conditional Completion & Stale Worker Rejection:**
   ```sql
   UPDATE "EXERCISE_SUBMISSIONS"
   SET ai_feedback = @feedback,
       ai_lease_token = NULL,
       ai_lease_until = NULL
   WHERE submission_id = @id AND ai_lease_token = @workerToken;
   ```
   If `rowsAffected == 0`, lease expired and another worker claimed the job; stale result is safely discarded.
3. **Terminal Failure & Max Retries:**
   Max retries = 3. If `ai_retry_count >= 3` and upstream AI fails, set `ai_feedback = 'FEEDBACK_UNAVAILABLE'`, `ai_lease_token = NULL`, `ai_lease_until = NULL`.
4. **AI Tutor Polly Resilience:**
   - Timeout: 10.0 seconds.
   - Circuit Breaker: 3 consecutive failures trips circuit for 30 seconds.
   - Fallback: Returns `AiTutorResponseDto("The AI Tutor is temporarily taking a break. Please review the textbook lesson content.", new(), isFallback: true)` on outage.
   - Rate limiting: Max 5 requests/min per student via ASP.NET Core RateLimiter.

---

### ADR-009: PostgreSQL pg_trgm GIN Indexing for Substring Search & Strict Pagination Validation

#### Context
1. Glossary and curriculum search use substring matching (`ILIKE '%term%'`). Standard B-tree indexes cannot index leading wildcards, resulting in unindexed full-table scans.
2. Inconsistent pagination validation allows negative or unbounded page requests.

#### Decision
1. **PostgreSQL Trigram GIN Indexes:**
   Enable the `pg_trgm` extension and create GIN indexes:
   ```sql
   CREATE EXTENSION IF NOT EXISTS pg_trgm;
   CREATE INDEX "IX_GLOSSARY_TERMS_term_ar_trgm" ON "GLOSSARY_TERMS" USING gin (term_ar_normalized gin_trgm_ops);
   CREATE INDEX "IX_GLOSSARY_TERMS_def_ar_trgm" ON "GLOSSARY_TERMS" USING gin (definition_ar_normalized gin_trgm_ops);
   CREATE INDEX "IX_GLOSSARY_TERMS_term_en_trgm" ON "GLOSSARY_TERMS" USING gin (term_en gin_trgm_ops);
   CREATE INDEX "IX_GLOSSARY_TERMS_def_en_trgm" ON "GLOSSARY_TERMS" USING gin (definition_en gin_trgm_ops);
   ```
2. **Normalized Text Storage:**
   Persist normalized Arabic columns (`term_ar_normalized`, `definition_ar_normalized`) updated on entity save using the standard C# `ArabicTextNormalizer`.
3. **Strict Pagination Validation:**
   - If `page < 1 || pageSize < 1` $\rightarrow$ reject with **`400 Bad Request` (`VALIDATION_FAILED`, "Page and PageSize must be greater than or equal to 1.")**.
   - If `pageSize > 50` $\rightarrow$ automatically clamp upper bound to 50 (`pageSize = Math.Min(pageSize, 50)`).
   - Default: `page = 1`, `pageSize = 20`.

---

### ADR-010: Configuration Security, Multi-Stage Health Checks & Cairo Timezone Boundaries

#### Context
1. Committing production connection strings or secrets in JSON files creates severe security vulnerabilities.
2. Binary health checks can cause orchestrators to terminate pods when a non-critical dependency (AI Tutor) experiences a transient outage.
3. Daily login streaks evaluated at UTC midnight reset Egyptian students' streaks at 2:00 AM / 3:00 AM local time.

#### Decision
1. **Configuration Security:**
   - Production secrets must be provided via environment variables (`ConnectionStrings__DefaultConnection`, `Jwt__Secret`, `AiService__InternalKey`). No production secrets may exist in `appsettings.Production.json`.
2. **Multi-Stage Health Checks:**
   - **`/health` (Liveness):** Returns 200 OK if ASP.NET Core process is responsive. Failure restarts the container.
   - **`/health/ready` (Readiness):**
     - Core Database (PostgreSQL): Critical. Failure returns **503 Unready**.
     - Auxiliary Services (Code Runner, AI Service): Non-critical. Failure returns **200 OK with `Status: Degraded`** and itemized diagnostics.
3. **Cairo Timezone Boundaries:**
   Daily login streaks evaluate calendar days using `Africa/Cairo` (`Egypt Standard Time`):
   ```csharp
   var cairoTz = TimeZoneInfo.FindSystemTimeZoneById(
       OperatingSystem.IsWindows() ? "Egypt Standard Time" : "Africa/Cairo");
   var todayCairo = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, cairoTz));
   ```
