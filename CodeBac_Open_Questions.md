# CodeBac — Phase 1 Open Questions & Stakeholder Decision Registry
> **Document Identifier:** `CB-OPEN-QUESTIONS-V2.3`  
> **Target System:** ASP.NET Core Web API (C# .NET 10) · PostgreSQL 16 (Neon)  
> **Status:** ACTIVE STAKEHOLDER REGISTRY (PENDING FORMAL SIGN-OFF)

---

## 📜 Revision History
| Version | Date | Author | Summary of Changes |
| :---: | :---: | :---: | :--- |
| **V1.0** | 2026-11-10 | Solo Backend Architect | Initial catalog of unresolved curriculum and schema consistency questions. |
| **V2.0** | 2026-11-10 | Senior Backend Architect | Refined questions around lesson completion mastery, attempt quotas, and parent linking codes. |
| **V2.1** | 2026-11-10 | Senior Backend Architect | Clarified dual-locking finalization and execution sequence vs. consumed attempt quotas. |
| **V2.2** | 2026-11-10 | Senior Backend Architect | Ratified execution leases (Q3), persisted quiz snapshots, durable hint reservations, and atomic quiz submissions. Explicitly designated 30-day linking code validity as provisional pending stakeholder decision (Q5). |
| **V2.3** | 2026-11-10 | Senior Backend Architect | Synchronized with ADR-002 through ADR-010 V2.3. Ratified active heartbeat renewal (6s interval / 15s duration), 4-tier submission finalization idempotency state machine, fully immutable quiz snapshot JSON schema (including quiz-level `scorePolicy`, `durationMinutes`, `gracePeriodMinutes`), durable quiz expiration commits, and full `STUDENT_HINT_CONSUMPTIONS` schema with nullable `consumed_at` and `idempotency_key`. Re-verified Q1, Q2, Q4, Q5 pending stakeholder status with Q5 provisionally set to 30 days. |

---

## 📌 Status Classification Guide
* `[PENDING STAKEHOLDER DECISION]`: Requires formal sign-off from project leadership or academic supervisors. Development implements the Architect Recommended option as the provisional baseline, but the final logic is not locked until signed off.
* `[RATIFIED TECHNICAL DECISION]`: Technical architecture approved by the Senior Backend Architect. Sealed and ready for implementation.

---

### Question 1: Lesson Completion Eligibility with Exhausted (Failed) Exercises
* **Status:** `[PENDING STAKEHOLDER DECISION]`
* **Related Sprints:** Sprint 2 (Task `BE-06`) & Sprint 3 (Task `BE-09`)
* **Context:**  
  When an exercise receives 5 failed submissions, its derived state becomes `Attempted` (Handbook Rule 3), unlocking the reference solution for self-study. The draft plan previously stated: *"If all exercises in parent lesson are now Solved/Attempted $\rightarrow$ update PROGRESS to completed and award 10 lesson points."*
* **The Problem:**  
  Allowing `Attempted` (5 failures) to mark a lesson completed and award +10 completion points creates an exploit: a student could submit empty or broken code 5 times for every exercise, earn full completion points, and complete the curriculum without learning anything.
* **Options:**
  * **Option A (Architect Recommended — Academic Rigor):** A lesson with exercises requires **100% of exercises to be `Solved` (`is_correct == true`)** to reach `completed` status and earn the 10 bonus points. Exhausting 5 attempts unlocks the reference solution for study, but lesson status remains `in_progress`.
  * **Option B (Lenient Progression):** An exhausted exercise allows the lesson to be marked `completed`, but **awards 0 lesson completion points** (points are earned only if all exercises were solved).
  * **Option C (Separate Status):** Introduce a new progress status `exhausted_unsolved` indicating the student finished attempts without mastery.
* **Resolution Milestone:** Must be resolved before the conclusion of Sprint 3 (Task `BE-09`). Provisional implementation follows **Option A**.

---

### Question 2: Dedicated Table for Hint Tracking (`STUDENT_HINT_CONSUMPTIONS`) vs Overloading `AI_INTERACTIONS`
* **Status:** `[PENDING STAKEHOLDER DECISION]`
* **Related Sprint:** Sprint 5 (Task `BE-10`)
* **Context:**  
  Schema V3 includes table `HINTS` (`hint_id`, `exercise_id`, `hint_number`, `content`), which contains authored hints for exercises. It does NOT track per-student consumption. Handbook Section 4.4 (Rule 9) worked around this by recording `"HINT_REQUEST_1"` in `AI_INTERACTIONS`.
* **The Problem:**  
  Using `AI_INTERACTIONS` conflates student conversational chat history with deterministic system hint consumption, overloads `lesson_id` with `exercise_id`, and cannot enforce the 2-hint limit via database constraints under concurrent requests.
* **Options:**
  * **Option A (Architect Recommended — Clean Architecture & Concurrency Safe):** Add a lightweight EF Core migration for table `STUDENT_HINT_CONSUMPTIONS`:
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
    This natively enforces durable reservations, client idempotency via `idempotency_key`, nullable `consumed_at` populated only upon successful AI response, and the hard 2-hint quota under concurrency.
  * **Option B (Strict Schema Freeze):** Retain `AI_INTERACTIONS`, but add a unique index on `(student_id, lesson_id, prompt)` where `prompt IN ('HINT_REQUEST_1', 'HINT_REQUEST_2')`.
* **Resolution Milestone:** Must be resolved before starting Sprint 5 (Task `BE-10`). Provisional implementation follows **Option A**.

---

### Question 3: Decoupled Submission Status, Heartbeat Leases, Finalization Idempotency & Canonical Runner Contract
* **Status:** `[RATIFIED TECHNICAL DECISION]`
* **Related Sprint:** Sprint 3 (Task `BE-09`) & Sprint 4 (Task `BE-11`, `BE-12`)
* **Decision:**  
  1. **Schema & Quota Decoupling:** Added enum `SubmissionStatus` (`Pending`, `Completed`, `TimedOut`, `Failed`, `ExecutionError`) and nullable `attempt_number` (`INT NULL CHECK (attempt_number BETWEEN 1 AND 5)`) with a partial unique index on `(student_id, exercise_id, attempt_number) WHERE attempt_number IS NOT NULL`.
  2. **Active Heartbeat Execution Lease Pattern:**
     - Stage 1 generates `lease_token = Guid.NewGuid()`, `lease_until = UtcNow.AddSeconds(15)`, and `lease_heartbeat_at = UtcNow`.
     - During external runner execution, a background timer executes a lightweight heartbeat extension every 6.0 seconds:
       ```sql
       UPDATE "EXERCISE_SUBMISSIONS"
       SET lease_until = NOW() + INTERVAL '15 seconds', lease_heartbeat_at = NOW()
       WHERE submission_id = @id AND lease_token = @token AND status = 'Pending' AND lease_until > NOW();
       ```
     - If the heartbeat updates 0 rows (lease reclaimed), the execution pipeline immediately cancels runner dispatch.
  3. **4-Tier Finalization Idempotency State Machine:**
     Stage 3 re-acquires the advisory lock (`pg_advisory_xact_lock`) keyed by `(student_id, exercise_id)` and evaluates four deterministic tiers:
     - **Tier A (First Finalization):** `status == 'Pending'` and active lease. Verifies consumed quota `< 5`. Sets `attempt_number = priorConsumed + 1`, updates status to `Completed` or `TimedOut`, clears lease fields, commits transaction, and returns HTTP 200 with result payload.
     - **Tier B (Duplicate Retry):** `status != 'Pending'` but caller's `submission_id` matches. Returns existing persisted `SubmissionResultDto` with HTTP 200 OK without re-evaluating quota or re-assigning attempt numbers.
     - **Tier C (Stale Reclaimed Execution):** `status == 'ExecutionError'` or `lease_token != @token` or `lease_until <= NOW()`. Rejects finalization and throws 409 `SUBMISSION_LEASE_EXPIRED`.
     - **Tier D (Quota Conflict):** `priorConsumed >= 5`. Sets `status = 'ExecutionError'`, `attempt_number = NULL`, clears lease, commits, and throws 409 `SUBMISSION_LIMIT_REACHED`.
  4. **Multi-Instance Safe Orphan Recovery:**
     A background worker runs every 30 seconds scanning for expired leases using `SELECT ... FOR UPDATE SKIP LOCKED` where `status = 'Pending' AND lease_until < NOW()`. Reclaims stale rows to `ExecutionError` with `attempt_number = NULL`, preserving full quota for the student.
  5. **Canonical Runner Contract & Dual-Timeout Hierarchy:**
     The runner returns a single JSON property `"executionStatus"` (`"Success"`, `"WrongAnswer"`, `"TimeLimitExceeded"`, `"MemoryLimitExceeded"`, `"RuntimeError"`, `"InfrastructureTimeout"`, `"RunnerUnavailable"`). Container execution timeout (5.0s) returns `"TimeLimitExceeded"` (`TimedOut`, consumes attempt). Transport/network timeouts (> 8.0s) return `"InfrastructureTimeout"` (`ExecutionError`, refunds quota).
  6. **Persisted Immutable Quiz Snapshots & Expiration Commit:**
     `QUIZ_ATTEMPTS.snapshot_data` (`jsonb`) permanently stores quiz parameters (`scorePolicy`, `durationMinutes`, `gracePeriodMinutes`, `maximumScore`), questions, options, and grading metadata. Grading strictly inspects the snapshot, never the live mutable `QUIZZES` table. On expiration, the attempt is durably committed to database as `Expired` before returning HTTP 409 `ATTEMPT_EXPIRED`.
  7. **Multi-Instance AI Background Processing:**
     AI evaluation worker uses PostgreSQL `SKIP LOCKED` with worker leases (`ai_lease_token`, `ai_lease_until`) and retry counts (max 3 retries), guaranteeing horizontal multi-instance safety without duplicate queue processing.
* **Quota Refund Rule:**  
  Infrastructure faults (`Failed`, `ExecutionError`) do NOT consume the student's 5-attempt quota (`attempt_number` remains `NULL`), preserving the execution audit row while allowing retry. Student executions (`Completed`, `TimedOut`) assign `attempt_number` and consume quota.

---

### Question 4: Weak-Topic Minimum Assessment Sample Size
* **Status:** `[PENDING STAKEHOLDER DECISION]`
* **Related Sprint:** Sprint 4 (Task `BE-12`)
* **Context:**  
  The weak-topic diagnostic query flags units/lessons where error rate exceeds 40% (`incorrect_count / total_questions > 0.40`).
* **The Problem:**  
  If a student attempts just 1 question in a unit and answers incorrectly, their error rate is 100%. Flagging the entire unit as a "Weak Topic" after a single question introduces extreme diagnostic noise and skews Socratic AI recommendations.
* **Options:**
  * **Option A (Architect Recommended):** Enforce a minimum sample threshold of **at least 5 questions attempted** in that unit/lesson before error rate calculation applies (`total_questions >= 5 && (incorrect_count / total_questions) > 0.40`).
  * **Option B:** Enforce a minimum of 3 questions attempted.
* **Resolution Milestone:** Must be resolved before completing Sprint 4 (Task `BE-12`). Provisional implementation follows **Option A**.

---

### Question 5: Parent Linking Code Expiration & Regeneration Policy
* **Status:** `[PENDING STAKEHOLDER DECISION]`
* **Related Sprint:** Sprint 5 (Task `BE-14` & Users Module)
* **Context:**  
  Each student is issued an 8-character linking code (`PARENT_LINKING_CODES`) during registration.
* **The Problem:**  
  The current schema has `created_at` and `is_used`, but no explicit expiration date. Permanent linking codes present a security risk if exposed or written down.
* **Options:**
  * **Option A (Architect Recommended — Provisional):** Enforce a **30-day expiration window** at query time (`created_at >= DateTime.UtcNow.AddDays(-30)`). If expired, the student can regenerate via `POST /api/v1/users/me/linking-code/regenerate`.
  * **Option B:** Codes never expire until used.
* **Resolution Milestone:** Must be resolved before Sprint 5 (Task `BE-14`). Provisional implementation follows **Option A** (`[PROVISIONAL — PENDING STAKEHOLDER CONFIRMATION Q5]`).

---

## 📋 Stakeholder Decision Summary Matrix

| Question # | Topic | Recommendation | Current Status | Blocker For |
| :---: | :--- | :--- | :---: | :--- |
| **Q1** | Lesson Completion with Exhausted Exercises | Option A (100% Solved required) | `[PENDING STAKEHOLDER DECISION]` | Sprint 3 Finalize |
| **Q2** | Dedicated Hint Consumption Table | Option A (Add `STUDENT_HINT_CONSUMPTIONS`) | `[PENDING STAKEHOLDER DECISION]` | Sprint 5 Start |
| **Q3** | Submission Lifecycle, Leases & Timeouts | Option A (Heartbeat Leases + Advisory Locks + Canonical Contract + Snapshots) | `[RATIFIED TECHNICAL DECISION]` | Ready |
| **Q4** | Weak-Topic Minimum Question Sample | Option A (Min 5 questions) | `[PENDING STAKEHOLDER DECISION]` | Sprint 4 Finalize |
| **Q5** | Parent Linking Code Expiration (30 Days) | Option A (30-day window [Provisional]) | `[PENDING STAKEHOLDER DECISION]` | Sprint 5 Finalize |
