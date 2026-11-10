# CodeBac — Phase 1 Execution Plan (Version 2.3)
> **Document Identifier:** `CB-PHASE1-EXEC-PLAN-V2.3`  
> **Matched Architecture:** `CodeBac_Backend_Engineering_Handbook.md`, `CodeBac_Architecture_Decisions.md` (V2.3), `CodeBac_Open_Questions.md` (V2.3)  
> **Target Framework:** ASP.NET Core Web API (C# .NET 10) · PostgreSQL 16 (Neon / Local) · EF Core  
> **Scope:** Phase 1: MVP Core Backend Delivery (Sprints 2 through 6 — Tasks `BE-05` to `BE-14`)  
> **Author:** Senior Backend Software Architect  

---

## 📜 Revision History
| Version | Date | Author | Summary of Changes |
| :---: | :---: | :---: | :--- |
| **V1.0** | 2026-11-10 | Solo Backend Architect | Initial execution roadmap and sprint task mapping. |
| **V2.0** | 2026-11-10 | Senior Backend Architect | Refactored non-blocking transactions, decoupled code runner proxy, and added RFC 7807 error catalog. |
| **V2.1** | 2026-11-10 | Senior Backend Architect | Added advisory locks, partial unique indexes for attempt quotas, and PostgreSQL `pg_trgm` GIN search. |
| **V2.2** | 2026-11-10 | Senior Backend Architect | Implemented execution leases (LeaseToken/LeaseUntil) for submissions and AI workers; defined persisted quiz snapshots; added durable hint reservations; formalized atomic quiz submissions and durable expiration commits; unified runner `executionStatus` JSON contract; aligned Q5 as provisional. |
| **V2.3** | 2026-11-10 | Senior Backend Architect | Aligned with ADR-002 through ADR-010 V2.3: Implemented submission active heartbeat renewal (6s interval / 15s lease duration), 4-tier submission finalization idempotency state machine, canonical runner JSON response contract with 5 concrete examples, fully immutable quiz snapshot JSON schema (including quiz-level scorePolicy, durationMinutes, gracePeriodMinutes), durable quiz expiration commit pattern, and durable hint reservation with idempotency_key and nullable consumed_at. Re-verified Q1, Q2, Q4, Q5 pending stakeholder status with Q5 provisionally set to 30 days. |

---

## 🧭 Executive Summary & Refined Architectural Baseline

Phase 0 is complete with all 37 domain entities mapped and active authentication endpoints. Phase 1 delivers the core educational engine: curriculum navigation, coding sandbox execution, exercise submissions with test evaluation, assessment quizzes, diagnostic weak-topic detection, Socratic AI tutoring, and student progress dashboards.

This Version 2.3 plan resolves all architectural weaknesses, race conditions, and ambiguities identified across iterations:
1. **Active Heartbeat Execution Leases & Quota Accounting:** Preserves complete execution audit history while separating execution sequence from consumed attempt quotas via nullable `attempt_number` and partial unique indexes. Protects long-running runner evaluations against premature orphan reclamation using a 6.0-second background heartbeat extending the 15.0-second lease window.
2. **4-Tier Finalization Idempotency State Machine:** Handles duplicate client retries gracefully (Tier B, returning HTTP 200 with stored result), rejects stale executions reclaimed by orphan recovery (Tier C, 409 `SUBMISSION_LEASE_EXPIRED`), and serializes final attempt numbers atomically under advisory locks (Tier A and Tier D).
3. **PostgreSQL-Safe Concurrency & Advisory Locking:** Submissions, hints, and quiz starts use PostgreSQL transaction advisory locks (`pg_advisory_xact_lock`) combined with storage engine check constraints (`attempt_number BETWEEN 1 AND 5`) and partial unique indexes.
4. **Atomic Points Idempotency:** Check-then-act logic is replaced with atomic `INSERT ... ON CONFLICT (student_id, reason) DO NOTHING`, incrementing `total_points` only when a new transaction row was actually inserted.
5. **PostgreSQL `pg_trgm` GIN Substring Search:** Substring search (`ILIKE '%term%'`) is backed by `pg_trgm` GIN indexes over persisted normalized text columns, ensuring zero client-side evaluation warnings.
6. **Persisted Immutable Quiz Snapshots & Expiration Commit:** Eliminates vulnerability to concurrent curriculum authoring edits by storing an immutable JSON snapshot (`snapshot_data`) on `QUIZ_ATTEMPTS` at start time, including quiz-level `scorePolicy`, `durationMinutes`, and `gracePeriodMinutes`. Grades strictly against the snapshot. Expired attempts are durably committed to the database before returning HTTP 409 `ATTEMPT_EXPIRED`.
7. **Canonical Runner Contract & Dual-Timeout Hierarchy:** Single JSON property `"executionStatus"` distinguishes student container timeouts (`"TimeLimitExceeded"`, consumes attempt) from transport/runner infrastructure faults (`"InfrastructureTimeout"`, refunds quota).
8. **Multi-Instance Durable AI Background Processing:** Durable background worker utilizing PostgreSQL `SKIP LOCKED` job claiming, worker leases (`ai_lease_token`, `ai_lease_until`), and max 3 retries.
9. **Durable Hint Reservations:** Natively prevents concurrent duplicate hint claiming via table `STUDENT_HINT_CONSUMPTIONS` with client `Idempotency-Key` headers, nullable `consumed_at`, and advisory locks, executing AI calls with zero open DB transactions.

---

## 🏛️ Architecture & Cross-Cutting Standards

### 1. Project Solution Organization
```text
src/
├── CodeBac.Domain/          # Pure C# domain entities, enums, common interfaces (Zero external deps)
├── CodeBac.Application/     # CQRS/Services, DTOs, FluentValidation, interfaces, business engines
├── CodeBac.Infrastructure/  # EF Core DbContext, PostgreSQL mappings, Identity, Polly HTTP clients, BackgroundWorkers
└── CodeBac.WebApi/          # Controllers, RFC 7807 ExceptionMiddleware, RateLimiting, Serilog, HealthChecks
```

### 2. Transaction Management Rules
* Direct injection of `CodeBacDbContext` in business services (no generic repository abstraction).
* **Rule:** An EF Core transaction (`await using var tx = await _db.Database.BeginTransactionAsync(...)`) must never enclose network I/O, compilation, or third-party API calls.
* **Pattern:** Read-Lock $\rightarrow$ Commit $\rightarrow$ Non-DB Work (with Heartbeat) $\rightarrow$ Write-Finalize $\rightarrow$ Commit.

### 3. Concurrency & Idempotency Strategy
* **Advisory Locks:** Transaction-scoped advisory locks serialize parallel reservations for the same student and resource:
  - Exercise Submission: `SELECT pg_advisory_xact_lock(hashtext('sub:' || @studentId || ':' || @exerciseId));` (Stage 1 and Stage 3)
  - Quiz Start: `SELECT pg_advisory_xact_lock(hashtext('quiz:' || @studentId || ':' || @quizId));`
  - Quiz Submission: `SELECT pg_advisory_xact_lock(hashtext('quiz_sub:' || @attemptId));`
  - Hint Allocation: `SELECT pg_advisory_xact_lock(hashtext('hint:' || @studentId || ':' || @exerciseId));` (Stage 1 and Stage 3)
* **Storage Constraints:**
  - `EXERCISE_SUBMISSIONS`: `CHECK (attempt_number BETWEEN 1 AND 5)` + Partial Unique Index:
    `CREATE UNIQUE INDEX "UX_EXERCISE_SUBMISSIONS_student_exercise_attempt" ON "EXERCISE_SUBMISSIONS" (student_id, exercise_id, attempt_number) WHERE attempt_number IS NOT NULL;`
  - `QUIZ_ATTEMPTS`: `CHECK (attempt_number BETWEEN 1 AND 3)` + `UNIQUE (student_id, quiz_id, attempt_number)`.
  - `QUIZ_ANSWERS`: `UNIQUE (attempt_id, question_id)`.
  - `POINTS_TRANSACTIONS`: Unique index on `(student_id, reason)` + atomic raw SQL `INSERT ... ON CONFLICT DO NOTHING`.
  - `PROGRESS`: Unique index on `(student_id, lesson_id)`.
  - `STUDENT_HINT_CONSUMPTIONS`: `UNIQUE (student_id, exercise_id, idempotency_key)` + partial unique index on `(student_id, exercise_id, hint_number) WHERE status IN ('Pending', 'Consumed')`.

### 4. API Error Handling (RFC 7807 Problem Details)
All controller endpoints return standard RFC 7807 Problem Details on failure:
```json
{
  "type": "https://codebac.org/errors/submission-limit-reached",
  "title": "Submission Limit Reached",
  "status": 409,
  "code": "SUBMISSION_LIMIT_REACHED",
  "detail": "The 5-attempt limit for this exercise was reached by a concurrent submission.",
  "errors": {},
  "correlationId": "4bf92f35-77b3-4a65-bd29-c70e4d7e35b7"
}
```
* Standard Business Error Codes:
  * `400`: `VALIDATION_FAILED`, `INVALID_LINK_CODE`, `INVALID_ANSWER_OPTION`
  * `401`: `INVALID_CREDENTIALS`, `TOKEN_EXPIRED`
  * `403`: `SOLUTION_LOCKED`, `EMAIL_NOT_VERIFIED`, `ACCOUNT_SUSPENDED`
  * `404`: `RESOURCE_NOT_FOUND`
  * `409`: `SUBMISSION_LIMIT_REACHED`, `SUBMISSION_LEASE_EXPIRED`, `HINT_LIMIT_REACHED`, `ATTEMPT_LIMIT_REACHED`, `ATTEMPT_ALREADY_SUBMITTED`, `ACTIVE_ATTEMPT_EXISTS`, `ATTEMPT_EXPIRED`, `EXERCISES_REQUIRED`
  * `429`: `RATE_LIMIT_EXCEEDED`
  * `503`: `RUNNER_UNAVAILABLE`, `AI_UNAVAILABLE`

### 5. Observability, Security & Timezones
* **Configuration Security:** Production secrets must be provided via environment variables (`ConnectionStrings__DefaultConnection`, `Jwt__Secret`). No plain-text credentials in `appsettings.Production.json`.
* **Multi-Stage Health Checks:**
  - `/health` (Liveness): 200 OK if ASP.NET Core process is responsive.
  - `/health/ready` (Readiness): PostgreSQL failure returns **503 Unready**; Auxiliary (Runner, AI) failure returns **200 OK (Status: Degraded)** with dependency diagnostics.
* **Cairo Timezone (`Africa/Cairo`):** Daily login streaks evaluate calendar days using Egypt Standard Time (`UTC+2` / `UTC+3`).

---

## 🏃 Detailed Sprint Execution Roadmap

```mermaid
flowchart TD
    subgraph Sprint2["Sprint 2: Curriculum & Glossary (BE-05, BE-06, BE-07)"]
        S2_1["Subjects & Units APIs"]
        S2_2["Lesson Detail & Progress Engine"]
        S2_3["Bilingual Glossary (pg_trgm GIN Search)"]
    end

    subgraph Sprint3["Sprint 3: Code Runner & Exercises (BE-08, BE-09)"]
        S3_1["ICodeRunner Proxy & Canonical Contract"]
        S3_2["3-Stage Submission Lifecycle Engine with Heartbeat Leases"]
        S3_3["Multi-Instance Durable AI Background Worker"]
        S3_4["Solution Unlock Guard (5 Consumed Attempts)"]
    end

    subgraph Sprint4["Sprint 4: Quizzes, Diagnostics & AI (BE-11, BE-12, BE-13)"]
        S4_1["Persisted Snapshot Quiz Engine"]
        S4_2["Weak-Topic Aggregator (Min 5 Sample)"]
        S4_3["FastAPI AI Tutor Proxy (Polly + Fallback)"]
    end

    subgraph Sprint5["Sprint 5: Hints & Dashboard (BE-10, BE-14)"]
        S5_1["Durable STUDENT_HINT_CONSUMPTIONS Engine"]
        S5_2["Student Dashboard Aggregator (< 400ms)"]
        S5_3["User Profile & Linking Code (30-day Provisional)"]
    end

    subgraph Sprint6["Sprint 6: Seeding & Production Readiness"]
        S6_1["Curriculum Seed Script (13 Units)"]
        S6_2["Automated Concurrency & Load Tests"]
        S6_3["Production Tuning & Pilot Deployment"]
    end

    Sprint2 --> Sprint3
    Sprint3 --> Sprint4
    Sprint4 --> Sprint5
    Sprint5 --> Sprint6
```

---

### 🔹 Sprint 2: Curriculum Navigation, Lessons & Bilingual Glossary
**Target Tasks:** `BE-05` (Curriculum APIs), `BE-06` (Lesson Detail & Progress Engine), `BE-07` (Bilingual Glossary API)  
**Estimated Complexity:** Medium · **Core Entities:** `Subject`, `Unit`, `Lesson`, `Summary`, `LearningResource`, `GlossaryTerm`, `Progress`, `PointsTransaction`, `StudentProfile`

#### 1. DTO Specifications (`CodeBac.Application/DTOs/Curriculum/` & `Glossary/`)
* `SubjectDto`: `Guid Id`, `string TitleAr`, `string TitleEn`, `string Description`, `int TotalLessons`, `int CompletedLessons`, `decimal ProgressPercentage`.
* `UnitDto`: `Guid Id`, `Guid SubjectId`, `string TitleAr`, `string TitleEn`, `string Description`, `int OrderIndex`, `List<LessonSummaryDto> Lessons`.
* `LessonSummaryDto`: `Guid Id`, `string TitleAr`, `string TitleEn`, `int OrderIndex`, `ProgressStatus Status`, `bool HasExercises`.
* `LessonDetailDto`: `Guid Id`, `Guid UnitId`, `string TitleAr`, `string TitleEn`, `string Content`, `string? VideoUrl`, `SummaryDto? Summary`, `List<LearningResourceDto> Resources`, `List<GlossaryTermDto> GlossaryTerms`, `int ExerciseCount`, `ProgressStatus Status`.
* `ProgressUpdateDto`: `ProgressStatus Status` (`not_started`, `in_progress`, `completed`).
* `GlossaryTermDto`: `Guid Id`, `string TermAr`, `string TermEn`, `string DefinitionAr`, `string DefinitionEn`.

#### 2. Endpoints & Controllers
* **`GET /api/v1/subjects`** `[Authorize]`
  * Returns active subjects. Uses `.AsNoTracking()`. Joins `PROGRESS` for students to compute completion.
* **`GET /api/v1/subjects/{id}/units`** `[Authorize]`
  * Returns units ordered by `OrderIndex`, with eagerly projected lessons and student completion status.
* **`GET /api/v1/lessons/{id}`** `[Authorize]`
  * Returns full lesson markdown, video URL, summary, and embedded glossary references.
  * Upserts a `PROGRESS` record setting `LastAccessedAt = DateTime.UtcNow` and `Status = InProgress` if currently `NotStarted`.
* **`PATCH /api/v1/lessons/{id}/progress`** `[Authorize(Roles = "student")]`
  * **Business Rule 1:** Count exercises for the lesson. If `exercisesCount > 0`, return **`409 Conflict` (`EXERCISES_REQUIRED`)**.
  * **Business Rule 2:** If `exercisesCount == 0`, allow marking status to `completed`.
  * **Business Rule 3:** Wrapped in an ACID transaction with atomic raw SQL points update:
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
* **`GET /api/v1/glossary`** `[Authorize]`
  * **Pagination Validation:** If `page < 1 || pageSize < 1` $\rightarrow$ return **`400 Bad Request` (`VALIDATION_FAILED`, "Page and PageSize must be greater than or equal to 1.")**.
  * Upper-bound clamping: `pageSize = Math.Min(pageSize, 50)`.
  * Search execution: Normalizes search token with `ArabicTextNormalizer.Normalize(search)` and executes `ILike` queries against `term_ar_normalized`, `definition_ar_normalized`, `term_en`, `definition_en`.
  * Evaluated server-side via PostgreSQL `pg_trgm` GIN indexes with zero client-side evaluation.

---

### 🔹 Sprint 3: Code Runner Proxy & Coding Exercises Engine
**Target Tasks:** `BE-08` (Code Runner Proxy), `BE-09` (Exercise Evaluation Engine)  
**Estimated Complexity:** High · **Core Entities:** `Exercise`, `ExerciseTestCase`, `ExerciseSubmission`, `PointsTransaction`, `StudentProfile`, `Progress`

#### 1. DTO Specifications & Canonical Runner Contract
* `RunRequest(string Language, string SourceCode, string? Stdin, int TimeoutSeconds = 5)`.
* `RunResult`: Canonical response contract mapping between Runner JSON and C#:
  ```csharp
  public record RunResult(
      [property: JsonPropertyName("success")] bool Success,
      [property: JsonPropertyName("executionStatus")] string ExecutionStatus, // "Success", "WrongAnswer", "TimeLimitExceeded", "MemoryLimitExceeded", "RuntimeError", "InfrastructureTimeout", "RunnerUnavailable"
      [property: JsonPropertyName("exitCode")] int ExitCode,
      [property: JsonPropertyName("stdout")] string Stdout,
      [property: JsonPropertyName("stderr")] string Stderr,
      [property: JsonPropertyName("executionTimeMs")] long ExecutionTimeMs
  );
  ```

##### Canonical Runner JSON Payloads
1. **Successful Test Case:**
   ```json
   {
     "success": true,
     "executionStatus": "Success",
     "exitCode": 0,
     "stdout": "15\n",
     "stderr": "",
     "executionTimeMs": 42
   }
   ```
2. **Wrong Answer:**
   ```json
   {
     "success": false,
     "executionStatus": "WrongAnswer",
     "exitCode": 0,
     "stdout": "14\n",
     "stderr": "",
     "executionTimeMs": 38
   }
   ```
3. **Student Execution Timeout (Container Time Limit Exceeded - 5.0s):**
   ```json
   {
     "success": false,
     "executionStatus": "TimeLimitExceeded",
     "exitCode": 124,
     "stdout": "",
     "stderr": "TimeLimitExceeded: process terminated after exceeding 5.000s limit",
     "executionTimeMs": 5002
   }
   ```
4. **Student Runtime / Syntax Error:**
   ```json
   {
     "success": false,
     "executionStatus": "RuntimeError",
     "exitCode": 1,
     "stdout": "",
     "stderr": "Traceback (most recent call last):\n  File \"main.py\", line 3, in <module>\nZeroDivisionError: division by zero",
     "executionTimeMs": 25
   }
   ```
5. **Infrastructure Fault / Runner Unavailable (Synthesized by Polly / Gateway):**
   ```json
   {
     "success": false,
     "executionStatus": "InfrastructureTimeout",
     "exitCode": -1,
     "stdout": "",
     "stderr": "CodeRunner connection timed out after 8000ms transport deadline.",
     "executionTimeMs": 8001
   }
   ```

* `ExerciseDetailDto`: `Guid Id`, `Guid LessonId`, `string Title`, `string Description`, `string StarterCode`, `int OrderIndex`, `int SubmissionsUsed`, `int SubmissionsRemaining`, `bool IsSolved`, `List<TestCaseDto> VisibleTestCases`.
* `ExerciseSubmissionDto`: `string Language` (must be `"python"`), `string SourceCode`.
* `SubmissionResultDto`: `Guid SubmissionId`, `SubmissionStatus Status`, `int? AttemptNumber`, `bool IsCorrect`, `int PassedTests`, `int TotalTests`, `string? AiFeedback`, `List<TestCaseResultDto> VisibleResults`, `bool SolutionUnlocked`.

#### 2. The Three-Stage Submission Lifecycle Engine with Heartbeat Leases

```csharp
// Stage 1: Reserve Attempt & Lease (Short DB Tx 1, <= 5ms, Advisory Locked)
Guid submissionId = Guid.NewGuid();
Guid leaseToken = Guid.NewGuid();
DateTime leaseUntil = DateTime.UtcNow.AddSeconds(15);

await using (var tx1 = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
{
    // Serialize concurrent reservations for this student & exercise
    await _db.Database.ExecuteSqlRawAsync(
        "SELECT pg_advisory_xact_lock(hashtext('sub:' || {0} || ':' || {1}))", studentId, exerciseId);

    // Count consumed quota (attempt_number IS NOT NULL) + active reservations (lease still valid)
    var consumedAttempts = await _db.ExerciseSubmissions
        .CountAsync(s => s.StudentId == studentId && s.ExerciseId == exerciseId && s.AttemptNumber != null);

    var activeReservations = await _db.ExerciseSubmissions
        .CountAsync(s => s.StudentId == studentId && s.ExerciseId == exerciseId && s.Status == SubmissionStatus.Pending && s.LeaseUntil > DateTime.UtcNow);

    if (consumedAttempts + activeReservations >= 5)
        throw new ProblemDetailsException(409, "SUBMISSION_LIMIT_REACHED", "Maximum 5 submissions reached.");

    var placeholder = new ExerciseSubmission
    {
        Id = submissionId,
        StudentId = studentId,
        ExerciseId = exerciseId,
        SubmittedCode = dto.SourceCode,
        AttemptNumber = null, // Assigned only upon successful student execution in Stage 3
        Status = SubmissionStatus.Pending,
        LeaseToken = leaseToken,
        LeaseUntil = leaseUntil,
        LeaseHeartbeatAt = DateTime.UtcNow,
        IsCorrect = false,
        SubmittedAt = DateTime.UtcNow
    };
    _db.ExerciseSubmissions.Add(placeholder);
    await _db.SaveChangesAsync();
    await tx1.CommitAsync();
}

// Stage 2: Code Execution with Background Heartbeat Renewal (Zero DB Locks)
var testCases = await _db.ExerciseTestCases
    .Where(tc => tc.ExerciseId == exerciseId)
    .OrderBy(tc => tc.OrderIndex)
    .AsNoTracking()
    .ToListAsync();

using var executionCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
using var heartbeatTimer = new PeriodicTimer(TimeSpan.FromSeconds(6));
var heartbeatTask = Task.Run(async () =>
{
    while (await heartbeatTimer.WaitForNextTickAsync(executionCts.Token))
    {
        // Extend lease by 15s from current time while pending
        int rows = await _db.Database.ExecuteSqlRawAsync(@"
            UPDATE ""EXERCISE_SUBMISSIONS""
            SET lease_until = NOW() + INTERVAL '15 seconds', lease_heartbeat_at = NOW()
            WHERE submission_id = {0} AND lease_token = {1} AND status = 'Pending' AND lease_until > NOW();",
            submissionId, leaseToken);

        if (rows == 0)
        {
            // Lease was reclaimed or cancelled; abort execution
            executionCts.Cancel();
            break;
        }
    }
}, executionCts.Token);

var runVerdicts = new List<TestCaseVerdict>();
bool allPassed = true;
var executionStatus = SubmissionStatus.Completed;

try
{
    foreach (var tc in testCases)
    {
        executionCts.Token.ThrowIfCancellationRequested();
        var result = await _codeRunner.ExecuteAsync(new RunRequest("python", dto.SourceCode, tc.Input, 5), executionCts.Token);
        
        // Check for student code timeout reported cleanly by runner sandbox
        if (result.ExecutionStatus == "TimeLimitExceeded" || result.ExitCode == 124)
        {
            executionStatus = SubmissionStatus.TimedOut;
            allPassed = false;
            runVerdicts.Add(new TestCaseVerdict(tc.Id, tc.IsHidden, false, result.Stdout, "TimeLimitExceeded: execution exceeded 5.0s", 5000));
            break;
        }

        bool passed = result.Success && result.Stdout.TrimEnd() == tc.ExpectedOutput.TrimEnd();
        if (!passed) allPassed = false;

        runVerdicts.Add(new TestCaseVerdict(tc.Id, tc.IsHidden, passed, result.Stdout, result.Stderr, result.ExecutionTimeMs));
    }
}
catch (OperationCanceledException) when (!executionCts.IsCancellationRequested)
{
    executionStatus = SubmissionStatus.ExecutionError;
    allPassed = false;
}
catch (TaskCanceledException)
{
    // Infrastructure transport timeout (HTTP connection hung or runner unreachable past 8s)
    executionStatus = SubmissionStatus.ExecutionError;
    allPassed = false;
}
catch (Exception)
{
    // Infrastructure failure: runner crashed, network dropped, or 5xx returned
    executionStatus = SubmissionStatus.Failed;
    allPassed = false;
}
finally
{
    executionCts.Cancel(); // Stop heartbeat timer loop
    try { await heartbeatTask; } catch (OperationCanceledException) { }
}

// Stage 3: 4-Tier Finalization Idempotency State Machine (Short DB Tx 2, <= 10ms, Advisory Locked)
int? finalAttemptNumber = null;
await using (var tx2 = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
{
    // Re-acquire identical advisory lock to serialize finalization
    await _db.Database.ExecuteSqlRawAsync(
        "SELECT pg_advisory_xact_lock(hashtext('sub:' || {0} || ':' || {1}))", studentId, exerciseId);

    var submission = await _db.ExerciseSubmissions.FindAsync(submissionId);
    if (submission == null)
        throw new ProblemDetailsException(404, "RESOURCE_NOT_FOUND", "Submission record missing.");

    // TIER B: Idempotent Duplicate Finalization Retry
    if (submission.Status != SubmissionStatus.Pending)
    {
        await tx2.RollbackAsync();
        return BuildSubmissionResultDto(submission); // Returns stored result with HTTP 200 OK
    }

    // TIER C: Stale Execution Lease Check
    if (submission.LeaseToken != leaseToken || submission.LeaseUntil <= DateTime.UtcNow)
    {
        await tx2.RollbackAsync();
        throw new ProblemDetailsException(409, "SUBMISSION_LEASE_EXPIRED", "The execution lease expired and was reclaimed.");
    }

    // TIER A & D: Active Execution Finalization
    submission.Status = executionStatus;
    submission.IsCorrect = allPassed;
    submission.LeaseToken = null; // Clear lease on finalization
    submission.LeaseUntil = null;

    if (executionStatus == SubmissionStatus.Completed || executionStatus == SubmissionStatus.TimedOut)
    {
        // Count consumed attempts while holding advisory lock
        var priorConsumed = await _db.ExerciseSubmissions
            .CountAsync(s => s.StudentId == studentId && s.ExerciseId == exerciseId && s.AttemptNumber != null && s.Id != submissionId);

        if (priorConsumed >= 5)
        {
            // TIER D: Quota Conflict
            submission.Status = SubmissionStatus.ExecutionError;
            submission.AttemptNumber = null;
            submission.AiFeedback = null;
            await _db.SaveChangesAsync();
            await tx2.CommitAsync();

            throw new ProblemDetailsException(409, "SUBMISSION_LIMIT_REACHED", "The 5-attempt limit was reached by a concurrent submission.");
        }
        else
        {
            // TIER A: Normal Successful Attempt Assignment
            finalAttemptNumber = priorConsumed + 1;
            submission.AttemptNumber = finalAttemptNumber;
            submission.AiFeedback = (executionStatus == SubmissionStatus.Completed) ? "PENDING" : null;
        }
    }
    else
    {
        // Infrastructure failure: keep attempt_number = NULL (quota refunded, execution audited)
        submission.AttemptNumber = null;
        submission.AiFeedback = null;
    }

    if (executionStatus == SubmissionStatus.Completed && allPassed && finalAttemptNumber != null)
    {
        // Atomic points insertion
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

        // Evaluate Lesson Completion (Pending Stakeholder Decision Q1)
        await EvaluateLessonCompletionAsync(studentId, exercise.LessonId);
    }

    await _db.SaveChangesAsync();
    await tx2.CommitAsync();
}

// Trigger Local In-Memory Signal for AI Review
if (executionStatus == SubmissionStatus.Completed)
{
    _aiFeedbackChannel.Writer.TryWrite(submissionId);
}
```

#### 3. Orphan Submission Recovery Background Service (`SubmissionOrphanRecoveryWorker.cs`)
* Runs periodically every 30 seconds.
* Reclaims expired orphaned submissions using PostgreSQL `SKIP LOCKED` so that multiple backend instances do not contend:
  ```sql
  UPDATE "EXERCISE_SUBMISSIONS"
  SET status = 'ExecutionError', lease_token = NULL, lease_until = NULL
  WHERE submission_id IN (
      SELECT submission_id FROM "EXERCISE_SUBMISSIONS"
      WHERE status = 'Pending' AND lease_until < NOW()
      ORDER BY submitted_at
      LIMIT 100
      FOR UPDATE SKIP LOCKED
  );
  ```
* Reclaimed submissions retain `attempt_number = NULL`, preserving full attempt quota for students affected by server crashes or hung network calls.

#### 4. Reference Solution Guard
* `GET /api/v1/exercises/{id}/solution` `[Authorize(Roles = "student")]`
  * Unlocked if `submissions.Any(s => s.IsCorrect) || submissions.Count(s => s.Status == SubmissionStatus.Completed || s.Status == SubmissionStatus.TimedOut) >= 5`.
  * Otherwise $\rightarrow$ throws **`403 Forbidden` (`SOLUTION_LOCKED`)**.

---

### 🔹 Sprint 4: Quizzes, Weak-Topic Aggregator & Socratic AI Tutor
**Target Tasks:** `BE-11` (Quiz Assessment Engine), `BE-12` (Weak-Topic SQL Diagnostic), `BE-13` (FastAPI AI Tutor Client)  
**Estimated Complexity:** High · **Core Entities:** `Quiz`, `Question`, `AnswerOption`, `QuizQuestion`, `QuizAttempt`, `QuizAnswer`, `AiInteraction`

#### 1. Persisted Immutable Quiz Snapshot Architecture
* **Creation on Start (`POST /api/v1/quizzes/{id}/start`):**
  * Acquires advisory lock: `SELECT pg_advisory_xact_lock(hashtext('quiz:' || @studentId || ':' || @quizId));`.
  * Check active attempt (`SubmittedAt == null`):
    - If expired (`StartedAt.AddMinutes(durationMinutes + gracePeriodMinutes) < DateTime.UtcNow`): execute dedicated transaction committing `status = 'Expired'`, `submitted_at = UtcNow`, `score = 0`, commit tx, then return **`409 Conflict` (`ATTEMPT_EXPIRED`)** (consumes attempt slot).
    - If active and not expired: return **`409 Conflict` (`ACTIVE_ATTEMPT_EXISTS`)** with `attemptId` to allow resuming.
  * Count consumed attempts: if $\ge 3 \rightarrow$ throw **`409 Conflict` (`ATTEMPT_LIMIT_REACHED`)**.
  * Shuffle questions and options deterministically, then write an **immutable JSON snapshot** into `QUIZ_ATTEMPTS.snapshot_data` (`jsonb`):
    ```json
    {
      "quiz": {
        "quizId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
        "quizVersion": 1,
        "title": "Python Control Flow Assessment",
        "durationMinutes": 15,
        "gracePeriodMinutes": 2,
        "scorePolicy": "HighestScore",
        "maximumScore": 100
      },
      "questions": [
        {
          "questionId": "c3b87910-639a-4c91-b3b3-199d799f9fa1",
          "questionText": "What does a while loop evaluate?",
          "questionType": "multiple_choice",
          "orderIndex": 1
        }
      ],
      "options": [
        {
          "optionId": "a1b2c3d4-0000-0000-0000-000000000001",
          "questionId": "c3b87910-639a-4c91-b3b3-199d799f9fa1",
          "optionText": "A boolean expression",
          "orderIndex": 1
        }
      ],
      "grading": {
        "c3b87910-639a-4c91-b3b3-199d799f9fa1": {
          "correctOptionId": "a1b2c3d4-0000-0000-0000-000000000001",
          "explanation": "A while loop tests a conditional expression.",
          "points": 10
        }
      }
    }
    ```
  * Return `{ attemptId, attemptNumber, startedAt, durationMinutes }`.
* **Attempt View (`GET /api/v1/quizzes/{id}/attempts/{attemptId}`):**
  * Validates ownership: `attempt.StudentId == currentUserId` (404 if mismatched).
  * Serializes questions and options directly from `snapshot_data`, with all grading metadata strictly stripped.
* **Atomic Submission (`POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit`):**
  * Acquires submission advisory lock: `SELECT pg_advisory_xact_lock(hashtext('quiz_sub:' || @attemptId));`.
  * Validates `attempt.SubmittedAt == null` (throws `409 ATTEMPT_ALREADY_SUBMITTED` if duplicate).
  * Validates expiration using `snapshot_data.quiz.durationMinutes` and `gracePeriodMinutes`: if expired, commits `status = 'Expired'`, `submitted_at = UtcNow`, `score = 0`, commits transaction, and returns **`409 ATTEMPT_EXPIRED`**.
  * Validates submitted answers exist in `snapshot_data` (foreign options throw `400 INVALID_ANSWER_OPTION`).
  * Grades answers strictly against `snapshot_data` (never queries mutable live `QUIZZES` table). Evaluates overall score according to `snapshot_data.quiz.scorePolicy`.
  * Inserts rows into `QUIZ_ANSWERS` (protected by constraint `UNIQUE (attempt_id, question_id)`).
  * Awards points via atomic raw SQL `INSERT ... ON CONFLICT (student_id, reason) DO NOTHING` in `POINTS_TRANSACTIONS` (`"quiz_q:{questionId}"`).
  * Sets `attempt.SubmittedAt = DateTime.UtcNow`, `attempt.Score = calculatedScore`, `attempt.Status = 'Completed'`. Commits transaction.

#### 2. Weak-Topic SQL Diagnostic Aggregator (`WeakTopicService.cs`)
* Enforces minimum sample threshold of **$\ge 5$ attempted questions** per unit (`[PENDING STAKEHOLDER DECISION Q4]`) before calculating `error_rate > 0.40`.

---

### 🔹 Sprint 5: Hints Engine & Student Analytics Dashboard
**Target Tasks:** `BE-10` (Socratic Progressive Hint Allocator), `BE-14` (Unified Student Dashboard)  
**Estimated Complexity:** Medium · **Core Entities:** `Hint`, `StudentProfile`, `Streak`, `Badge`, `StudentBadge`, `Progress`, `ParentLinkingCode`, `StudentHintConsumption`

#### 1. Durable Socratic Progressive Hint Allocator (`STUDENT_HINT_CONSUMPTIONS`)
* `POST /api/v1/exercises/{id}/hints` `[Authorize(Roles = "student")]`
* Requires client header `Idempotency-Key: <UUID>`.
* **Database Schema:**
  ```sql
  CREATE TABLE "STUDENT_HINT_CONSUMPTIONS" (
      consumption_id  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
      student_id      UUID NOT NULL REFERENCES "USERS"(user_id) ON DELETE CASCADE,
      exercise_id     UUID NOT NULL REFERENCES "EXERCISES"(exercise_id) ON DELETE CASCADE,
      hint_number     INT NOT NULL CHECK (hint_number IN (1, 2)),
      idempotency_key UUID NOT NULL,
      status          VARCHAR(20) NOT NULL CHECK (status IN ('Pending', 'Consumed', 'Refunded')),
      content         TEXT NULL,
      lease_token     UUID NULL,
      lease_until     TIMESTAMPTZ NULL,
      consumed_at     TIMESTAMPTZ NULL,
      refunded_at     TIMESTAMPTZ NULL,
      created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
      CONSTRAINT uq_hint_student_exercise_key UNIQUE (student_id, exercise_id, idempotency_key)
  );
  CREATE UNIQUE INDEX uq_active_hint_quota 
  ON "STUDENT_HINT_CONSUMPTIONS" (student_id, exercise_id, hint_number) 
  WHERE status IN ('Pending', 'Consumed');
  ```
* **Non-Blocking 3-Stage Workflow with Durable Reservations:**
  * **Stage 1 (Reserve, Short DB Tx):**
    Acquire advisory lock: `SELECT pg_advisory_xact_lock(hashtext('hint:' || @studentId || ':' || @exerciseId));`.
    Check idempotency key: if existing row found for `(student_id, exercise_id, idempotency_key)`:
    - If `status == 'Consumed'`: return cached hint content immediately (200 OK).
    - If `status == 'Pending'` and lease active: return 409 `HINT_GENERATION_IN_PROGRESS`.
    Count active hints: `COUNT(*) WHERE status IN ('Pending', 'Consumed')`. If $\ge 2 \rightarrow$ 409 `HINT_LIMIT_REACHED`.
    Next hint number = count + 1.
    Query authored `HINTS` table where `exercise_id == exerciseId && hint_number == nextHintNumber`.
    - If authored hint exists: insert into `STUDENT_HINT_CONSUMPTIONS` with `status = 'Consumed'`, `consumed_at = UtcNow`, `content = authored.Content`, commit tx, return content.
    - If dynamic AI needed: insert reservation with `status = 'Pending'`, `hint_number = nextHintNumber`, `idempotency_key = idempotencyKey`, `lease_token = Guid.NewGuid()`, `lease_until = DateTime.UtcNow.AddSeconds(15)`, `consumed_at = NULL`. Commit tx (release locks).
  * **Stage 2 (AI Generation, Zero DB Locks):**
    Call FastAPI `/internal/v1/hint` with prompt `$"HINT_REQUEST_{nextHintNumber}"` and 5.0s Polly timeout.
  * **Stage 3 (Finalize, Short DB Tx):**
    Acquire advisory lock. Load reservation: verify `status == 'Pending'` and `lease_token == requestLeaseToken` and `lease_until >= DateTime.UtcNow`.
    - If AI succeeded: update `status = 'Consumed'`, `content = response.Content`, `consumed_at = UtcNow`, `lease_token = NULL`, `lease_until = NULL`, commit.
    - If AI failed: update `status = 'Refunded'`, `refunded_at = UtcNow`, `lease_token = NULL`, `lease_until = NULL`, commit. Quota is 100% refunded.

#### 2. Student Dashboard Aggregator (`GET /api/v1/users/me/dashboard`)
* Optimized query bundle targeting $< 400\text{ ms}$ response:
  1. Points & Opt-in from `STUDENT_PROFILES`.
  2. Current Streak & Longest Streak from `STREAKS` (evaluated against `Africa/Cairo` calendar day).
  3. Earned Badges from `STUDENT_BADGES` joined to `BADGES`.
  4. Global Curriculum Progress from `PROGRESS`.
  5. Active Weak Topics from `WeakTopicService`.
* Exposes `GET /api/v1/users/me/linking-code` returning `{ code, isUsed, expiresAt }` (enforcing 30-day validity window as **`[PROVISIONAL — PENDING STAKEHOLDER CONFIRMATION Q5]`**).

---

### 🔹 Sprint 6: Curriculum Seeding, Performance & Pilot Readiness
**Target Tasks:** Seed Data, Automated Test Harness, Performance Tuning & Deployment  
**Estimated Complexity:** Medium-High

#### 1. Curriculum Seed Runner
* Populates 13 Units, Lessons, Python exercises, test cases, quiz questions, and glossary terms with persisted normalized Arabic text (`term_ar_normalized`, `definition_ar_normalized`).

#### 2. Test Suites & Verification Matrix
* **Unit Tests (`CodeBac.Domain.Tests`):**
  * Streak calculation logic across Egypt Standard Time midnight boundaries.
  * Deterministic SplitMix64 shuffle uniformity.
  * Arabic text normalizer accuracy.
* **Integration Tests (`CodeBac.IntegrationTests`):**
  * **Concurrent Submission Race Tests:** 10 simultaneous requests asserting exactly 5 attempts are consumed and duplicate numbers cannot be assigned.
  * **Submission Heartbeat Lease Extension Test:** Long-running execution extending lease every 6 seconds succeeds without orphan recovery interference.
  * **Orphan Recovery Safe Race Test:** Orphan recovery daemon correctly reclaims expired pending submissions via `SKIP LOCKED` while skipping active executions holding unexpired leases.
  * **Stale Worker Finalization Rejection Test:** Execution completing after its lease was reclaimed is rejected with 409 `SUBMISSION_LEASE_EXPIRED` without incrementing quota.
  * **Quiz Immutable Snapshot Isolation Test:** Updating live questions or options in the `QUIZZES` table does not alter student attempt views or grading results for ongoing attempts.
  * **Quiz Expiration Durable Commit Test:** Submitting or resuming an expired quiz attempt durably commits `status = 'Expired'` and returns 409 `ATTEMPT_EXPIRED`.
  * **Hint Reservation Idempotency & Race Tests:** Duplicate concurrent hint requests with the same `Idempotency-Key` return identical responses without consuming double quota.
  * **Atomic Points Deduplication Concurrency Test:** Parallel completion calls execute atomic raw SQL `INSERT ... ON CONFLICT DO NOTHING`, incrementing `total_points` exactly once.
* **Measurable Load Tests (k6 / NBomber):**
  * Environment: Neon Staging Database (seeded with 1,000 lessons and 10,000 glossary terms).
  * Concurrency: 50 concurrent virtual users.
  * Target: P95 response time $< 150\text{ ms}$ for `/subjects` and `/glossary`, and $< 400\text{ ms}$ for `/users/me/dashboard`.

---

## 🚦 Task Dependency Matrix

```text
Task BE-05 (Curriculum APIs) ────┐
Task BE-06 (Lesson Progress) ────┼──> Task BE-09 (Exercise Grading Engine) ──> Task BE-14 (Student Dashboard)
Task BE-07 (Bilingual Glossary) ─┘                                            │
                                                                              │
Task BE-08 (ICodeRunner Proxy) ──────> Task BE-09 ────────────────────────────┤
                                                                              │
Task BE-11 (Quiz Engine) ────────────> Task BE-12 (Weak-Topic Calculator) ───┼──> Task BE-13 (AI Tutor Proxy)
                                                                              │
Task BE-10 (Hints Engine) ───────────────────────────────────────────────────┘
```
