# CodeBac — Phase 1 Granular Implementation Checklist
> **Document Identifier:** `CB-PHASE1-CHECKLIST-V2.3`  
> **Matched Architecture:** `CodeBac_Phase1_Execution_Plan_V2.md` (V2.3) & `CodeBac_Architecture_Decisions.md` (V2.3)  
> **Target Framework:** ASP.NET Core Web API (C# .NET 10) · PostgreSQL 16 (Neon / Local) · EF Core  
> **Status:** READY FOR SPRINT 2 EXECUTION

---

## 📜 Revision History
| Version | Date | Author | Summary of Changes |
| :---: | :---: | :---: | :--- |
| **V1.0** | 2026-11-10 | Solo Backend Architect | Initial task punch list from day one to graduation defense. |
| **V2.0** | 2026-11-10 | Senior Backend Architect | Added acceptance criteria and testing requirements per sprint task. |
| **V2.1** | 2026-11-10 | Senior Backend Architect | Added advisory locks, partial unique indexes, and `pg_trgm` GIN index migration tasks. |
| **V2.2** | 2026-11-10 | Senior Backend Architect | Added execution lease fields & validation, persisted quiz snapshot migration & grading, durable hint reservation lifecycle, atomic quiz submission with durable expiration commit, and multi-instance AI worker tests. |
| **V2.3** | 2026-11-10 | Senior Backend Architect | Aligned with ADR-002 through ADR-010 V2.3: Added tasks for submission active heartbeat renewal (6s interval / 15s lease), 4-tier finalization idempotency handling, canonical runner JSON response contracts with 5 concrete examples, fully immutable quiz snapshot JSON schema (including quiz-level scorePolicy, durationMinutes, gracePeriodMinutes), durable quiz expiration commits, and full STUDENT_HINT_CONSUMPTIONS schema (idempotency_key, nullable consumed_at). Added exhaustive integration test specifications per Section 9. Re-verified Q1, Q2, Q4, Q5 pending stakeholder status with Q5 provisionally set to 30 days. |

---

## 📌 Instructions for Developers
- Complete each task sequentially within its assigned sprint.
- Every task includes explicit **Acceptance Criteria (AC)** and **Testing Requirements**.
- Mark items as completed (`- [x]`) upon successful automated test passage.

---

## 🏃 Sprint 2: Curriculum Navigation, Lessons & Bilingual Glossary

### 2.1 Curriculum DTOs & Validation Contracts (Task `BE-05-A`)
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/SubjectDto.cs`
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/UnitDto.cs`
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/LessonSummaryDto.cs`
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/LessonDetailDto.cs`
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/SummaryDto.cs`
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/LearningResourceDto.cs`
- [x] Create `src/CodeBac.Application/DTOs/Curriculum/ProgressUpdateDto.cs`
- [x] Create `src/CodeBac.Application/Validators/ProgressUpdateValidator.cs` using FluentValidation
  * **Acceptance Criteria:** DTOs accurately represent domain entities without circular navigation references.
  * **Testing:** Validator unit tests verifying valid and invalid progress statuses.

### 2.2 Subjects & Units Navigation Controller (Task `BE-05-B`)
- [x] Create `src/CodeBac.WebApi/Controllers/SubjectsController.cs`
- [x] Implement `GET /api/v1/subjects`:
  - [x] Use `.AsNoTracking()` for read queries.
  - [x] If authenticated user is a student, compute `CompletedLessons` count and `ProgressPercentage` per subject.
  - [x] Filter by `IsDeleted == false`.
- [x] Implement `GET /api/v1/subjects/{id}/units`:
  - [x] Eagerly project units ordered by `OrderIndex`.
  - [x] Include nested ordered lessons with student completion status.
  - [x] Return 404 if subject does not exist.
  * **Acceptance Criteria:** Responds in $< 150\text{ ms}$ on 1,000 lessons. Zero N+1 SQL queries generated.
  * **Testing:** Integration tests asserting subject list and unit hierarchy against seeded database.

### 2.3 Lesson Detail & Progress Engine (Task `BE-06`)
- [x] Create `src/CodeBac.WebApi/Controllers/LessonsController.cs`
- [x] Implement `GET /api/v1/lessons/{id}`:
  - [x] Fetch lesson markdown content, video URL, summary, and learning resources.
  - [x] Eagerly fetch associated glossary terms.
  - [x] If student accesses for the first time, insert/upsert `PROGRESS` record with `Status = InProgress` and `LastAccessedAt = DateTime.UtcNow`.
- [x] Implement `PATCH /api/v1/lessons/{id}/progress`:
  - [x] Check exercise count: `var count = await db.Exercises.CountAsync(e => e.LessonId == id)`.
  - [x] If `count > 0`: reject manual completion with **`409 Conflict` (`EXERCISES_REQUIRED`)**.
  - [x] If `count == 0`:
    - [x] Wrap in ACID transaction: `await using var tx = await db.Database.BeginTransactionAsync()`.
    - [x] Upsert `PROGRESS` record setting `Status = completed`, `CompletionPercentage = 100.0`.
    - [x] Atomically insert points via raw SQL:
      ```csharp
      var rows = await _db.Database.ExecuteSqlRawAsync(@"
          INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
          VALUES ({0}, {1}, 10, {2}, {3})
          ON CONFLICT (student_id, reason) DO NOTHING;",
          Guid.NewGuid(), studentId, $"lesson:{id}", DateTime.UtcNow);

      if (rows > 0)
      {
          await _db.Database.ExecuteSqlRawAsync(@"
              UPDATE ""STUDENT_PROFILES"" SET total_points = total_points + 10 WHERE student_id = {0};",
              studentId);
      }
      ```
    - [x] Commit transaction.
  * **Acceptance Criteria:** Reject manual completion if exercises exist; award 10 points exactly once; handle concurrent PATCH requests idempotently.
  * **Testing:** Integration tests verifying 409 when exercises exist, 200 + 10 points when 0 exercises, and second PATCH does not award extra points.

### 2.4 Bilingual Glossary API with pg_trgm GIN Indexes (Task `BE-07`)
- [x] Create `src/CodeBac.Application/DTOs/Glossary/GlossaryTermDto.cs`
- [x] Create `src/CodeBac.Application/Common/ArabicTextNormalizer.cs`:
  - [x] Remove Arabic diacritics (Tashkeel: `َ`, `ً`, `ُ`, `ٌ`, `ِ`, `ٍ`, `ْ`, `ّ`).
  - [x] Normalize Hamzas (`أ`, `إ`, `آ` $\rightarrow$ `ا`).
  - [x] Normalize Taa Marbuta (`ة` $\rightarrow$ `ه`).
  - [x] Normalize Alef Maksura (`ى` $\rightarrow$ `ي`).
- [x] Add `TermArNormalized` and `DefinitionArNormalized` properties to `GlossaryTerm` entity.
- [x] Create EF Core migration enabling `pg_trgm` and adding GIN trigram indexes:
  ```sql
  CREATE EXTENSION IF NOT EXISTS pg_trgm;
  CREATE INDEX "IX_GLOSSARY_TERMS_term_ar_trgm" ON "GLOSSARY_TERMS" USING gin (term_ar_normalized gin_trgm_ops);
  CREATE INDEX "IX_GLOSSARY_TERMS_def_ar_trgm" ON "GLOSSARY_TERMS" USING gin (definition_ar_normalized gin_trgm_ops);
  CREATE INDEX "IX_GLOSSARY_TERMS_term_en_trgm" ON "GLOSSARY_TERMS" USING gin (term_en gin_trgm_ops);
  CREATE INDEX "IX_GLOSSARY_TERMS_def_en_trgm" ON "GLOSSARY_TERMS" USING gin (definition_en gin_trgm_ops);
  ```
- [x] Create `src/CodeBac.WebApi/Controllers/GlossaryController.cs`
- [x] Implement `GET /api/v1/glossary`:
  - [x] **Pagination Validation:** If `page < 1 || pageSize < 1` $\rightarrow$ return **`400 Bad Request` (`VALIDATION_FAILED`, "Page and PageSize must be greater than or equal to 1.")**.
  - [x] Clamp upper bound: `pageSize = Math.Min(pageSize, 50)`.
  - [x] Normalize search token with `ArabicTextNormalizer.Normalize(search)`.
  - [x] Apply server-side `ILike` search across `TermArNormalized`, `DefinitionArNormalized`, `TermEn`, `DefinitionEn`.
  - [x] Verify zero client-side evaluation warnings.
  - [x] Return `PagedResult<GlossaryTermDto>`.
  * **Acceptance Criteria:** Paginated results with max 50 items; Arabic variations match accurately; execution time $< 100\text{ ms}$ on 10,000 terms via GIN index scan.
  * **Testing:** Unit tests on `ArabicTextNormalizer`; integration test querying terms in Arabic and English; test verifying 400 when `pageSize < 1`.

---

## 🏃 Sprint 3: Code Runner Proxy & Coding Exercises Engine

### 3.1 Code Runner Client Proxy & Canonical Contract (Task `BE-08`)
- [ ] Verify `src/CodeBac.Application/Interfaces/ICodeRunner.cs`:
  - [ ] Map canonical `string ExecutionStatus` in `RunResult` (`"Success"`, `"WrongAnswer"`, `"TimeLimitExceeded"`, `"MemoryLimitExceeded"`, `"RuntimeError"`, `"InfrastructureTimeout"`, `"RunnerUnavailable"`).
  - [ ] Configure `JsonPropertyName("executionStatus")`.
- [ ] Implement `src/CodeBac.Infrastructure/Services/CodeRunnerClient.cs`:
  - [ ] Configure `HttpClient` with 8.0s transport timeout (higher than the 5.0s container sandbox limit).
  - [ ] Configure Polly Circuit Breaker: 3 consecutive failures trips circuit for 15s.
  - [ ] Distinguish timeouts:
    - [ ] If runner responds HTTP 200 with `ExecutionStatus == "TimeLimitExceeded"` or `ExitCode == 124`: returns `RunResult` representing student execution timeout (`TimedOut`, consumes attempt).
    - [ ] If `TaskCanceledException` occurs past 8.0s (HTTP transport timeout), network drops, or runner returns 5xx: translate to `ProblemDetailsException(503, "RUNNER_UNAVAILABLE")` (infrastructure failure, quota refunded).
- [ ] Create `src/CodeBac.WebApi/Controllers/CodeController.cs`:
  - [ ] `POST /api/v1/code/run` (interactive execution for scratchpad; rate limited to 10 runs/min).
  - [ ] `GET /api/v1/code/languages` (returns `["python"]`).
  * **Acceptance Criteria:** Student code timeout (5.0s) returns HTTP 200 payload from runner; HTTP transport failure (>8.0s) throws 503 and is marked as infrastructure failure; circuit breaker opens when runner is down.
  * **Testing:** Mock HTTP handler testing success, wrong answer, runtime error, student execution timeout (exit code 124), transport timeout past 8.0s, and runner outage.

### 3.2 Exercise Detail & Starter Code Endpoint (Task `BE-09-A`)
- [ ] Create `src/CodeBac.Application/DTOs/Exercises/ExerciseDetailDto.cs`
- [ ] Create `src/CodeBac.Application/DTOs/Exercises/TestCaseDto.cs`
- [ ] Create `src/CodeBac.WebApi/Controllers/ExercisesController.cs`
- [ ] Implement `GET /api/v1/exercises/{id}`:
  - [ ] Returns problem statement, starter code, and only visible test cases (`IsHidden == false`).
  - [ ] Calculates `SubmissionsUsed` and `SubmissionsRemaining` (`5 - count`).
  - [ ] Computes `IsSolved` based on any prior submission with `IsCorrect == true`.
  * **Acceptance Criteria:** Hidden test cases are never returned in the payload.
  * **Testing:** Unit test confirming `IsHidden == true` test cases are excluded.

### 3.3 Three-Stage Exercise Submission Lifecycle with Heartbeat Leases (Task `BE-09-B`)
- [ ] Add `SubmissionStatus` enum (`Pending`, `Completed`, `TimedOut`, `Failed`, `ExecutionError`), `AttemptNumber` (`INT NULL`), `LeaseToken` (`UUID NULL`), `LeaseUntil` (`TIMESTAMPTZ NULL`), and `LeaseHeartbeatAt` (`TIMESTAMPTZ NULL`) to `ExerciseSubmission`.
- [ ] Add partial unique index:
  `CREATE UNIQUE INDEX "UX_EXERCISE_SUBMISSIONS_student_exercise_attempt" ON "EXERCISE_SUBMISSIONS" (student_id, exercise_id, attempt_number) WHERE attempt_number IS NOT NULL;`
- [ ] Implement `POST /api/v1/exercises/{id}/submit`:
  - [ ] **Stage 1 (Reserve Attempt & Lease):**
    - [ ] Open ACID transaction (`ReadCommitted`).
    - [ ] Acquire PostgreSQL advisory lock: `SELECT pg_advisory_xact_lock(hashtext('sub:' || {0} || ':' || {1}))`.
    - [ ] Count consumed attempts (`AttemptNumber != null`) + active reservations (`Status == Pending && LeaseUntil > DateTime.UtcNow`).
    - [ ] If `total >= 5` $\rightarrow$ throw **`409 Conflict` (`SUBMISSION_LIMIT_REACHED`)**.
    - [ ] Insert placeholder `ExerciseSubmission` with `Status = Pending`, `AttemptNumber = null`, `LeaseToken = Guid.NewGuid()`, `LeaseUntil = DateTime.UtcNow.AddSeconds(15)`, `LeaseHeartbeatAt = DateTime.UtcNow`.
    - [ ] Commit transaction (releasing DB connection in $< 5\text{ ms}$).
  - [ ] **Stage 2 (Isolated Code Execution with Background Heartbeat):**
    - [ ] Query all test cases for exercise (visible + hidden) with `.AsNoTracking()`.
    - [ ] Start background heartbeat timer renewing lease every 6.0 seconds:
      ```sql
      UPDATE "EXERCISE_SUBMISSIONS"
      SET lease_until = NOW() + INTERVAL '15 seconds', lease_heartbeat_at = NOW()
      WHERE submission_id = @id AND lease_token = @token AND status = 'Pending' AND lease_until > NOW();
      ```
    - [ ] Execute student code against test inputs via `ICodeRunner.ExecuteAsync()`.
    - [ ] If result reports `ExecutionStatus == "TimeLimitExceeded"` or `ExitCode == 124` $\rightarrow$ set `Status = TimedOut`.
    - [ ] If `TaskCanceledException` (HTTP transport timeout past 8s) or network connection drops $\rightarrow$ set `Status = ExecutionError` (infrastructure failure).
    - [ ] If runner returns 5xx error $\rightarrow$ set `Status = Failed` (infrastructure failure).
    - [ ] Stop heartbeat timer on completion or error.
  - [ ] **Stage 3 (4-Tier Finalization Idempotency State Machine):**
    - [ ] Open new ACID transaction (`ReadCommitted`).
    - [ ] Re-acquire advisory lock: `SELECT pg_advisory_xact_lock(hashtext('sub:' || {0} || ':' || {1}))`.
    - [ ] Load submission record:
      - [ ] **Tier B (Duplicate Retry):** If `submission.Status != Pending`, rollback transaction and return existing stored `SubmissionResultDto` with HTTP 200 OK.
      - [ ] **Tier C (Stale Reclaimed Execution):** If `submission.LeaseToken != leaseToken || submission.LeaseUntil <= UtcNow`, rollback transaction and throw **`409 Conflict` (`SUBMISSION_LEASE_EXPIRED`)**.
    - [ ] Count consumed attempts (`AttemptNumber != null && Id != submissionId`) while holding advisory lock.
    - [ ] If `Status == Failed || Status == ExecutionError`: Keep `AttemptNumber = null`, clear `LeaseToken`, `LeaseUntil`, commit (quota refunded, audit retained).
    - [ ] If `Status == Completed || Status == TimedOut`:
      - [ ] **Tier D (Quota Conflict):** If `priorConsumed >= 5`, update `Status = ExecutionError`, `AttemptNumber = null`, clear lease fields, commit, and throw **`409 Conflict` (`SUBMISSION_LIMIT_REACHED`)**.
      - [ ] **Tier A (Normal Assignment):** Assign `AttemptNumber = priorConsumed + 1`, clear lease fields.
    - [ ] If `Status == Completed && allPassed == true && AttemptNumber != null`:
      - [ ] Atomically insert points via raw SQL:
        ```csharp
        var rows = await _db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
            VALUES ({0}, {1}, 20, {2}, {3})
            ON CONFLICT (student_id, reason) DO NOTHING;",
            Guid.NewGuid(), studentId, $"exercise:{exerciseId}", DateTime.UtcNow);

        if (rows > 0)
        {
            await _db.Database.ExecuteSqlRawAsync(@"
                UPDATE ""STUDENT_PROFILES"" SET total_points = total_points + 20 WHERE student_id = {0};",
                studentId);
        }
        ```
      - [ ] Check lesson completion (pending stakeholder confirmation on Q1).
    - [ ] If `Status == Completed`: Set `AiFeedback = "PENDING"`.
    - [ ] Commit transaction.
  - [ ] **Stage 4 (Durable AI Background Dispatch):**
    - [ ] Signal local in-memory worker: `_aiFeedbackChannel.Writer.TryWrite(submissionId)`.
  - [ ] Return `SubmissionResultDto`:
    - [ ] Return only `{ passed: bool }` for hidden test cases.
  * **Acceptance Criteria:** Database transaction is NOT held during code execution; attempt count strictly stops at 5; infrastructure failures do not consume quota; finalization is serialized by advisory lock; stale runner executions rejected via lease check; duplicate retries return stored result.
  * **Testing:** Concurrency integration test firing 10 simultaneous submissions asserting exactly 5 consumed attempts; concurrency test simulating two submissions for the same student and exercise finalizing simultaneously, asserting advisory lock serializes them into distinct sequential attempt numbers without unique constraint collisions; test simulating stale runner completion after lease expiry asserting 409 rejection; test verifying duplicate retry returns HTTP 200.

### 3.4 Multi-Instance Durable AI Background Worker & Lease Recovery (Task `BE-09-C`)
- [ ] Add `AiLeaseToken` (`UUID NULL`), `AiLeaseUntil` (`TIMESTAMPTZ NULL`), and `AiRetryCount` (`INT DEFAULT 0`) to `ExerciseSubmission`.
- [ ] Create `src/CodeBac.Infrastructure/BackgroundJobs/AiFeedbackWorker.cs` (`BackgroundService`):
  - [ ] On startup and periodic loop: claim pending jobs using PostgreSQL `SKIP LOCKED` with worker lease:
    ```sql
    WITH cte AS (
        SELECT submission_id FROM "EXERCISE_SUBMISSIONS"
        WHERE (ai_feedback = 'PENDING' OR (ai_feedback = 'PROCESSING' AND ai_lease_until < NOW()))
          AND status = 'Completed' AND ai_retry_count < 3
        ORDER BY submitted_at ASC LIMIT 1 FOR UPDATE SKIP LOCKED
    )
    UPDATE "EXERCISE_SUBMISSIONS" s 
    SET ai_feedback = 'PROCESSING', ai_lease_token = @workerToken, ai_lease_until = NOW() + INTERVAL '30 seconds', ai_retry_count = s.ai_retry_count + 1
    FROM cte WHERE s.submission_id = cte.submission_id
    RETURNING s.submission_id, s.exercise_id, s.submitted_code;
    ```
  - [ ] Call `IAiService.GetCodeFeedbackAsync()`.
  - [ ] Commit conditionally:
    ```sql
    UPDATE "EXERCISE_SUBMISSIONS" SET ai_feedback = @feedback, ai_lease_token = NULL, ai_lease_until = NULL
    WHERE submission_id = @id AND ai_lease_token = @workerToken;
    ```
  - [ ] If `ai_retry_count >= 3` and failure occurs: mark `ai_feedback = 'FEEDBACK_UNAVAILABLE'`, clear lease.
- [ ] Create `src/CodeBac.Infrastructure/BackgroundJobs/SubmissionOrphanRecoveryWorker.cs`:
  - [ ] Periodically check for submissions where `status = 'Pending' AND lease_until < NOW()` using PostgreSQL `SKIP LOCKED`.
  - [ ] Mark as `status = 'ExecutionError'`, `attempt_number = null`, `lease_token = null`, `lease_until = null` (refunding quota).
  * **Acceptance Criteria:** Zero lost feedback jobs on restart; safe across multiple replicas; orphaned submissions auto-healed without race conditions.
  * **Testing:** Integration test simulating application restart with pending AI feedback jobs; test asserting two worker instances cannot claim the same submission.

### 3.5 Reference Solution Guard (Task `BE-09-D`)
- [ ] Implement `GET /api/v1/exercises/{id}/solution`:
  - [ ] Query student submissions for `(studentId, exerciseId)`.
  - [ ] If `submissions.Any(s => s.IsCorrect) || submissions.Count(s => s.Status == SubmissionStatus.Completed || s.Status == SubmissionStatus.TimedOut) >= 5`: return `{ solutionCode = exercise.SolutionCode }`.
  - [ ] Otherwise: return **`403 Forbidden` (`SOLUTION_LOCKED`)**.
  * **Acceptance Criteria:** Solution remains inaccessible to students who have $< 5$ failed attempts and haven't solved it yet. Counts both `Completed` and `TimedOut` attempts.
  * **Testing:** Tests verifying 403 on attempts 0..4 (unsolved) and 200 on attempt 5 or when solved.

---

## 🏃 Sprint 4: Quizzes, Weak Topics & Socratic AI Tutor

### 4.1 Quiz Start & Persisted Immutable Snapshots (Task `BE-11-A`)
- [ ] Add `SnapshotData` (`jsonb`) to `QuizAttempt` entity and configure EF Core mapping.
- [ ] Add table constraint `UNIQUE (attempt_id, question_id)` to `QuizAnswer`.
- [ ] Create `src/CodeBac.Application/DTOs/Assessments/QuizDto.cs`, `QuizQuestionDto.cs`, `AnswerOptionDto.cs`
- [ ] Create `src/CodeBac.WebApi/Controllers/QuizzesController.cs`
- [ ] Implement `POST /api/v1/quizzes/{id}/start`:
  - [ ] Acquire PostgreSQL advisory lock: `SELECT pg_advisory_xact_lock(hashtext('quiz:' || {0} || ':' || {1}))`.
  - [ ] Check active attempt (`SubmittedAt == null`):
    - [ ] If expired (`DateTime.UtcNow > StartedAt.AddMinutes(duration + gracePeriod)`):
      - [ ] Open dedicated transaction: update `status = 'Expired'`, `submitted_at = UtcNow`, `score = 0`.
      - [ ] Commit transaction immediately.
      - [ ] Return **`409 Conflict` (`ATTEMPT_EXPIRED`)** (consumes attempt quota slot).
    - [ ] If active and not expired: return **`409 Conflict` (`ACTIVE_ATTEMPT_EXISTS`)** with `attemptId` to allow resuming.
  - [ ] Count consumed attempts (`SubmittedAt != null || Status == Expired`): if $\ge 3 \rightarrow$ throw **`409 Conflict` (`ATTEMPT_LIMIT_REACHED`)**.
  - [ ] Shuffle questions and options deterministically, then persist immutable JSON snapshot into `QUIZ_ATTEMPTS.snapshot_data`:
    - [ ] Quiz: `quizId`, `quizVersion`, `title`, `durationMinutes`, `gracePeriodMinutes`, `scorePolicy`, `maximumScore`.
    - [ ] Questions: `questionId`, `questionText`, `questionType`, `orderIndex`.
    - [ ] Options: `optionId`, `questionId`, `optionText`, `orderIndex`.
    - [ ] Server grading metadata: `correctOptionId`, `explanation`, `points`.
  - [ ] Save new `QuizAttempt` with assigned `AttemptNumber`.
  - [ ] Return `{ attemptId, attemptNumber, startedAt, durationMinutes }`.
- [ ] Implement `GET /api/v1/quizzes/{id}/attempts/{attemptId}`:
  - [ ] Verify ownership: `attempt.StudentId == currentUserId` (return 404 if mismatched).
  - [ ] Serialize question/option set directly from `SnapshotData` with grading fields stripped.
  - [ ] Return randomized view with remaining time.
  * **Acceptance Criteria:** Strict maximum 3 attempts; active attempt can be resumed; expired attempts consume quota and are committed to DB before returning 409; questions/options isolated from live edits; score policy embedded in snapshot.
  * **Testing:** Integration test verifying attempt snapshot remains immutable when source question records are modified or deleted.

### 4.2 Atomic Quiz Submission & Grading Engine (Task `BE-11-B`)
- [ ] Implement `POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit`:
  - [ ] Acquire submission advisory lock: `SELECT pg_advisory_xact_lock(hashtext('quiz_sub:' || @attemptId));`.
  - [ ] Load attempt inside transaction: verify `attempt.StudentId == currentUserId` (404 if mismatched) and `attempt.SubmittedAt == null` (409 `ATTEMPT_ALREADY_SUBMITTED` if duplicate).
  - [ ] Check expiration against snapshot's `durationMinutes` and `gracePeriodMinutes`: if expired, commit `status = 'Expired'`, `submitted_at = UtcNow`, `score = 0`, commit tx, and throw **`409 Conflict` (`ATTEMPT_EXPIRED`)**.
  - [ ] Validate submitted answers exist in `SnapshotData` (foreign options throw `400 INVALID_ANSWER_OPTION`).
  - [ ] Grade each answer against `SnapshotData` (never query live `QUIZZES` table).
  - [ ] Save answers into `QUIZ_ANSWERS` (protected by constraint `UNIQUE (attempt_id, question_id)`).
  - [ ] Calculate score based on `snapshot_data.quiz.scorePolicy` (`HighestScore` vs `LatestScore`).
  - [ ] Award 5 points per correct answer (first time achieved) via atomic `INSERT ... ON CONFLICT DO NOTHING` in `POINTS_TRANSACTIONS` (`"quiz_q:{questionId}"`).
  - [ ] Mark `attempt.SubmittedAt = DateTime.UtcNow`, `attempt.Score = calculatedScore`, `attempt.Status = 'Completed'`.
  - [ ] Commit transaction.
  - [ ] Return `QuizResultDto` with question explanations from snapshot.
  * **Acceptance Criteria:** Simultaneous submissions serialized cleanly; duplicate submission rejected with 409; expired attempt durably committed; points awarded once per correct question; grading immune to curriculum changes.
  * **Testing:** Integration tests with score verification, expiration enforcement, and concurrent submit serialization.

### 4.3 Weak-Topic SQL Diagnostic Aggregator (Task `BE-12`)
- [ ] Implement `src/CodeBac.Application/Services/WeakTopicService.cs`:
  - [ ] Query `QUIZ_ANSWERS` grouped by Unit/Lesson.
  - [ ] Enforce minimum sample threshold: `TotalQuestions >= 5` (`[PENDING STAKEHOLDER DECISION Q4]`).
  - [ ] Calculate `errorRate = (double)IncorrectCount / TotalQuestions`.
  - [ ] Filter topics where `errorRate > 0.40`.
- [ ] Implement `GET /api/v1/progress/weak-topics` in `src/CodeBac.WebApi/Controllers/ProgressController.cs`:
  - [ ] Returns `List<WeakTopicDto>`.
  * **Acceptance Criteria:** Ignores units with $< 5$ attempted questions; accurately identifies topics with $> 40\%$ error rate.
  * **Testing:** Unit/Integration test asserting weak topic calculation under various answer distributions.

### 4.4 Socratic AI Tutor Client Proxy (Task `BE-13`)
- [ ] Verify `src/CodeBac.Application/Interfaces/IAiService.cs`
- [ ] Implement `src/CodeBac.Infrastructure/Services/AiServiceClient.cs`:
  - [ ] Configure `HttpClient` with 10.0s timeout and `X-Internal-Key` header.
  - [ ] Polly Circuit Breaker: 3 consecutive failures $\rightarrow$ open for 30s.
  - [ ] Fallback: return pre-authored textbook guidance when circuit is open or times out.
- [ ] Create `src/CodeBac.WebApi/Controllers/AiController.cs`:
  - [ ] `POST /api/v1/ai/tutor`:
    - [ ] Validate student query length $\le 500$ chars.
    - [ ] Fetch student's current weak topics from `WeakTopicService`.
    - [ ] Fetch recent chat messages from `AI_INTERACTIONS`.
    - [ ] Dispatch to FastAPI `/internal/v1/tutor`.
    - [ ] Log prompt and response to `AI_INTERACTIONS`.
    - [ ] Return `AiTutorResponseDto`.
  - [ ] Apply ASP.NET Core rate limiting: 5 requests/min per student.
  * **Acceptance Criteria:** Returns graceful fallback on AI failure without HTTP 500; rate limit enforced; logs interaction.
  * **Testing:** Tests verifying Polly circuit breaker and fallback response when mock AI service is offline.

---

## 🏃 Sprint 5: Hints Engine & Student Analytics Dashboard

### 5.1 Durable Socratic Hint Allocator (Task `BE-10`)
- [ ] Create entity `StudentHintConsumption` (`consumption_id`, `student_id`, `exercise_id`, `hint_number`, `idempotency_key`, `status`, `content`, `lease_token`, `lease_until`, `consumed_at`, `refunded_at`) (`[PENDING STAKEHOLDER DECISION Q2]`).
- [ ] Add unique constraints:
  ```sql
  ALTER TABLE "STUDENT_HINT_CONSUMPTIONS" ADD CONSTRAINT uq_hint_student_exercise_key UNIQUE (student_id, exercise_id, idempotency_key);
  CREATE UNIQUE INDEX uq_active_hint_quota ON "STUDENT_HINT_CONSUMPTIONS" (student_id, exercise_id, hint_number) WHERE status IN ('Pending', 'Consumed');
  ```
- [ ] Implement `POST /api/v1/exercises/{id}/hints` in `ExercisesController.cs` (accepts `Idempotency-Key` header):
  - [ ] **Stage 1 (Reserve, Short DB Tx):**
    - [ ] Acquire advisory lock: `SELECT pg_advisory_xact_lock(hashtext('hint:' || @studentId || ':' || @exerciseId));`.
    - [ ] Check existing idempotency key: if found and `status == 'Consumed'`, return cached content immediately. If `status == 'Pending'` and lease active, return 409 `HINT_GENERATION_IN_PROGRESS`.
    - [ ] Count active hints: `COUNT(*) WHERE status IN ('Pending', 'Consumed')`. If $\ge 2 \rightarrow$ throw **`409 Conflict` (`HINT_LIMIT_REACHED`)**.
    - [ ] Next hint number = count + 1.
    - [ ] Query authored `HINTS` table where `exercise_id == exerciseId && hint_number == nextHintNumber`.
    - [ ] If authored hint exists: insert with `status = 'Consumed'`, `consumed_at = UtcNow`, `content = hint.Content`, commit tx, return content.
    - [ ] If authored hint does NOT exist: insert reservation with `status = 'Pending'`, `hint_number = nextHintNumber`, `idempotency_key = idempotencyKey`, `lease_token = Guid.NewGuid()`, `lease_until = DateTime.UtcNow.AddSeconds(15)`, `consumed_at = NULL`. Commit tx (releasing locks).
  - [ ] **Stage 2 (AI Generation, Zero DB Locks):**
    - [ ] Call FastAPI `/internal/v1/hint` with prompt `$"HINT_REQUEST_{nextHintNumber}"` and 5.0s Polly timeout.
  - [ ] **Stage 3 (Finalize, Short DB Tx):**
    - [ ] Acquire advisory lock. Load reservation: verify `status == 'Pending'` and `lease_token == requestLeaseToken` and `lease_until >= DateTime.UtcNow`.
    - [ ] If AI generation succeeded: update `status = 'Consumed'`, `content = response.Content`, `consumed_at = UtcNow`, `lease_token = NULL`, `lease_until = NULL`, commit.
    - [ ] If AI generation failed / timed out: update `status = 'Refunded'`, `refunded_at = UtcNow`, `lease_token = NULL`, `lease_until = NULL`, commit. Quota is 100% refunded.
  - [ ] **Orphan Reservation Recovery:**
    - [ ] Add background job marking reservations with `status = 'Pending' AND lease_until < NOW()` as `status = 'Refunded'`.
  * **Acceptance Criteria:** Strict 2-hint limit per exercise; authored hints prioritized; zero DB tx during AI HTTP calls; AI failure refunds quota; concurrent requests cannot claim the same hint number; idempotent retries supported.
  * **Testing:** Concurrency test verifying parallel hint requests cannot claim the same hint number; test verifying AI failure refunds quota; test verifying idempotent client retry.

### 5.2 Student Analytics Dashboard Aggregator (Task `BE-14`)
- [ ] Create `src/CodeBac.Application/DTOs/Progress/StudentDashboardDto.cs`
- [ ] Create `src/CodeBac.WebApi/Controllers/UsersController.cs`:
  - [ ] Implement `GET /api/v1/users/me/dashboard`:
    - [ ] Fetch `TotalPoints` and leaderboard status from `STUDENT_PROFILES`.
    - [ ] Fetch current login streak from `STREAKS` (evaluated against `Africa/Cairo` calendar day).
    - [ ] Fetch earned badges from `STUDENT_BADGES` joined to `BADGES`.
    - [ ] Fetch overall curriculum completion percentage from `PROGRESS`.
    - [ ] Fetch active weak topics from `WeakTopicService`.
    - [ ] Return aggregated payload in a single response.
  - [ ] Implement `GET /api/v1/users/me` (user profile).
  - [ ] Implement `PUT /api/v1/users/profile` (update profile details).
  - [ ] Implement `GET /api/v1/users/me/linking-code`:
    - [ ] Check if existing code created $> 30\text{ days}$ ago (`[PROVISIONAL — PENDING STAKEHOLDER CONFIRMATION Q5]`): if expired, mark expired or allow regenerate.
    - [ ] Return `{ code, isUsed, expiresAt }`.
  * **Acceptance Criteria:** Responds in $< 400\text{ ms}$; accurate aggregation across 5 data domains.
  * **Testing:** Integration test asserting correctness of all fields in the dashboard payload.

---

## 🏃 Sprint 6: Curriculum Seeding, Performance & Pilot Readiness

### 6.1 Curriculum Seed Runner
- [ ] Create `src/CodeBac.Infrastructure/Persistence/Seeders/CurriculumSeeder.cs`:
  - [ ] Populate 13 Units for Secondary 1 Computer Science.
  - [ ] Populate Lessons with markdown content and unlisted video URLs.
  - [ ] Populate Python exercises with starter code, reference solutions, and test cases.
  - [ ] Populate formative quiz questions with answer options and explanations.
  - [ ] Populate bilingual glossary terms with pre-computed normalized Arabic text (`term_ar_normalized`, `definition_ar_normalized`).
  * **Acceptance Criteria:** Seed script is idempotent; can run on clean database without foreign key errors.

### 6.2 Automated Test Suites & Exhaustive Concurrency Validation
- [ ] Run full xUnit test harness (`CodeBac.Domain.Tests` and `CodeBac.IntegrationTests`):
  - [ ] **Submission 5-Attempt Boundary & Concurrency Test:** 10 simultaneous requests asserting exactly 5 attempts are consumed and duplicate numbers cannot be assigned.
  - [ ] **Submission Heartbeat Lease Extension Test:** Long-running execution extending lease every 6 seconds succeeds without orphan recovery interference.
  - [ ] **Submission Orphan Recovery Race Test:** Verify that when a worker crashes during Stage 2, the orphan recovery daemon claims and marks the abandoned submission as `ExecutionError` via `SKIP LOCKED`, while skipping active executions whose leases are maintained by heartbeat.
  - [ ] **Stale Worker Finalization Rejection Test:** Simulate an execution whose lease expired/reclaimed; when the worker finally calls Stage 3 finalization, verify it detects the expired lease/token mismatch and throws 409 `SUBMISSION_LEASE_EXPIRED` without modifying the student's attempt quota.
  - [ ] **Finalization Idempotency Retries Test:** Verify that repeating the finalization request for an already completed submission returns HTTP 200 with the original result DTO without re-executing quota checks or incrementing attempt numbers.
  - [ ] **Quiz Immutable Snapshot Isolation Test:** Start a quiz attempt, mutate or delete source questions/options in `QUIZZES`/`QUESTIONS`/`ANSWER_OPTIONS`, and verify student attempt viewing and submission grading use the original snapshot without discrepancy.
  - [ ] **Quiz Expiration Durable Commit Test:** Start a quiz, simulate expiration past duration + grace period, call submit or start, and verify the attempt is durably recorded in the database as `Expired` with `score = 0` and `submitted_at` set, returning 409 `ATTEMPT_EXPIRED`.
  - [ ] **Hint Reservation Idempotency & Race Tests:** Send 2 concurrent hint requests with different idempotency keys asserting exactly 1 reservation succeeds, and send 2 identical requests with the same idempotency key asserting only 1 reservation row is created.
  - [ ] **Atomic Points Deduplication Concurrency Test:** Parallel completion calls execute atomic raw SQL `INSERT ... ON CONFLICT DO NOTHING`, incrementing `total_points` exactly once.
  - [ ] **Cairo Streak Calculation Test:** Verify daily login streaks evaluate correctly across Egypt Standard Time (`UTC+2`/`UTC+3`) midnight boundaries.
  * **Acceptance Criteria:** 100% test pass rate with zero flaky tests across all concurrency scenarios.

### 6.3 Performance Tuning & Health Check Readiness
- [ ] Verify production connection string is read from environment variable `ConnectionStrings__DefaultConnection` with pool parameters (`MaxPoolSize=20;MinPoolSize=2;ConnectionIdleLifetime=15;`).
- [ ] Implement `/health` (liveness) and `/health/ready` (readiness: DB critical, auxiliary degraded).
- [ ] Execute load test (k6) verifying P95 response time $< 150\text{ ms}$ on `/subjects` and `/glossary`, and $< 400\text{ ms}$ on `/dashboard` under 50 concurrent virtual users.
  * **Acceptance Criteria:** Zero memory leaks, zero database connection pool exhaustion under load.
