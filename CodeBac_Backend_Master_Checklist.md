# CodeBac — Solo Backend Master Execution Checklist

> **Document Identifier:** `CB-BACKEND-CHECKLIST-V1.0`  
> **Matched Architecture:** `CodeBac_Backend_Engineering_Handbook.md` & `CodeBac_Software_Requirements_Specification_SRS.md`  
> **Target Framework:** ASP.NET Core Web API (C# .NET 10) · PostgreSQL 16 (Neon) · EF Core · Npgsql  
> **Role:** Solo Backend Engineer & Architect  

---

## 📌 How to Use This Checklist
- This is your **granular, step-by-step punch list** from day one until graduation project defense.
- Every single folder, project file, entity, migration, service, controller, and test case is mapped with a checkbox (`- [ ]`).
- Mark items as completed (`- [x]`) as you code to track your exact project completion percentage.

---

## 🏁 Phase 0: Foundation, Scaffolding & Database Setup (Sprint 1)

### 0.1 Directory Structure & Solution Scaffolding
- [x] Create root solution folder: `CodeBac.Backend/`
- [x] Create `src/` and `tests/` folders
- [x] Initialize git repository and create comprehensive `.gitignore` for Visual Studio / .NET
- [x] Create blank solution file: `dotnet new sln -n CodeBac`
- [x] Create Domain class library: `dotnet new classlib -n CodeBac.Domain -o src/CodeBac.Domain -f net10.0`
- [x] Create Application class library: `dotnet new classlib -n CodeBac.Application -o src/CodeBac.Application -f net10.0`
- [x] Create Infrastructure class library: `dotnet new classlib -n CodeBac.Infrastructure -o src/CodeBac.Infrastructure -f net10.0`
- [x] Create WebApi project: `dotnet new webapi -n CodeBac.WebApi -o src/CodeBac.WebApi -f net10.0`
- [x] Create Unit Tests project: `dotnet new xunit -n CodeBac.Domain.Tests -o tests/CodeBac.Domain.Tests -f net10.0`
- [x] Create Integration Tests project: `dotnet new xunit -n CodeBac.IntegrationTests -o tests/CodeBac.IntegrationTests -f net10.0`
- [x] Add all 6 projects to `CodeBac.sln`
- [x] Set up project references:
  - [x] `CodeBac.Application` references `CodeBac.Domain`
  - [x] `CodeBac.Infrastructure` references `CodeBac.Application` and `CodeBac.Domain`
  - [x] `CodeBac.WebApi` references `CodeBac.Application` and `CodeBac.Infrastructure`
  - [x] `CodeBac.Domain.Tests` references `CodeBac.Domain`
  - [x] `CodeBac.IntegrationTests` references `CodeBac.WebApi` and `CodeBac.Infrastructure`

---

### 0.2 NuGet Packages Installation
- [x] **`CodeBac.Domain`:**
  - [x] Verify zero external framework dependencies (pure C# domain models).
- [x] **`CodeBac.Application`:**
  - [x] Install `FluentValidation.DependencyInjectionExtensions` (11.x+)
  - [x] Install `Microsoft.Extensions.Logging.Abstractions`
- [x] **`CodeBac.Infrastructure`:**
  - [x] Install `Npgsql.EntityFrameworkCore.PostgreSQL` (10.x+)
  - [x] Install `Microsoft.EntityFrameworkCore.Tools`
  - [x] Install `Microsoft.AspNetCore.Identity.EntityFrameworkCore`
  - [x] Install `Microsoft.Extensions.Http.Polly`
  - [x] Install `System.IdentityModel.Tokens.Jwt`
  - [x] Install `Microsoft.IdentityModel.Tokens`
- [x] **`CodeBac.WebApi`:**
  - [x] Install `Microsoft.EntityFrameworkCore.Design`
  - [x] Install `Microsoft.AspNetCore.Authentication.JwtBearer`
  - [x] Install `Serilog.AspNetCore` and `Serilog.Sinks.Console`
  - [x] Install `Swashbuckle.AspNetCore` (Swagger / OpenAPI)
- [x] **`CodeBac.IntegrationTests`:**
  - [x] Install `Microsoft.AspNetCore.Mvc.Testing`
  - [x] Install `Testcontainers.PostgreSql`
  - [x] Install `FluentAssertions`

---

### 0.3 Internal Folder Architecture Creation
- [x] In `CodeBac.Domain/`:
  - [x] Create folder: `Common/`
  - [x] Create folder: `Enums/`
  - [x] Create folder: `Entities/`
- [x] In `CodeBac.Application/`:
  - [x] Create folder: `Common/` (Results, Exceptions, Paged Models)
  - [x] Create folder: `DTOs/` (Auth, Curriculum, Exercises, Quizzes, Progress, Gamification, Review)
  - [x] Create folder: `Interfaces/` (Persistence, Identity, Runner, AI, Email)
  - [x] Create folder: `Services/`
  - [x] Create folder: `Validators/`
- [x] In `CodeBac.Infrastructure/`:
  - [x] Create folder: `Persistence/` (DbContext, Configurations, Migrations)
  - [x] Create folder: `Identity/` (AppUser, IdentityService, TokenService)
  - [x] Create folder: `Services/` (CodeRunnerClient, AiServiceClient, EmailSender)
  - [x] Create folder: `BackgroundJobs/` (Exam timers, cleanup)
- [x] In `CodeBac.WebApi/`:
  - [x] Create folder: `Controllers/`
  - [x] Create folder: `Middleware/` (Exceptions, CorrelationId)
  - [x] Create folder: `Extensions/`

---

### 0.4 Domain Enums & Base Classes (`CodeBac.Domain`)
- [x] Create `Common/BaseEntity.cs` (Guid `Id`, DateTime `CreatedAt`)
- [x] Create `Common/ISoftDeletable.cs` (bool `IsDeleted`)
- [x] Create `Enums/UserRole.cs` (`student`, `parent`, `admin`, `reviewer`)
- [x] Create `Enums/GenderType.cs` (`male`, `female`)
- [x] Create `Enums/SummaryScope.cs` (`lesson`, `unit`)
- [x] Create `Enums/ProgressStatus.cs` (`not_started`, `in_progress`, `completed`)
- [x] Create `Enums/BadgeLevel.cs` (`bronze`, `silver`, `gold`, `platinum`)
- [x] Create `Enums/RevisionStatus.cs` (`draft`, `pending_review`, `approved`, `rejected`)
- [x] Create `Enums/ReviewDecision.cs` (`approved`, `rejected`, `needs_revision`)

---

### 0.5 Domain Relational Entities — All 37 Tables (`CodeBac.Domain/Entities/`)
- [x] **Identity & Parents (Cluster 1):**
  - [x] `User.cs` (UserId, FullName, Email, Gender, Role, EmailVerified, IsActive, CreatedAt)
  - [x] `StudentProfile.cs` (StudentId, TotalPoints, LeaderboardOptIn, CreatedAt)
  - [x] `ParentLinkingCode.cs` (CodeId, StudentId, Code, IsUsed, CreatedAt, UsedAt)
  - [x] `ParentStudentRelationship.cs` (RelationshipId, ParentId, StudentId, CreatedAt)
- [x] **Curriculum & Content (Cluster 2):**
  - [x] `Subject.cs` (SubjectId, TitleAr, TitleEn, Description, IsDeleted, CreatedAt)
  - [x] `Unit.cs` (UnitId, SubjectId, TitleAr, TitleEn, Description, OrderIndex, IsDeleted, CreatedAt)
  - [x] `Lesson.cs` (LessonId, UnitId, TitleAr, TitleEn, Content, OrderIndex, IsDeleted, CreatedAt, UpdatedAt)
  - [x] `LearningResource.cs` (ResourceId, LessonId, ResourceType, Url, Caption, IsDeleted, CreatedAt)
  - [x] `GlossaryTerm.cs` (TermId, TermAr, TermEn, DefinitionAr, DefinitionEn, IsDeleted, CreatedAt)
  - [x] `LessonGlossaryTerm.cs` (LessonId, TermId — Composite PK)
  - [x] `Summary.cs` (SummaryId, LessonId, Scope, Content, IsDeleted, CreatedAt)
- [x] **Coding Exercises (Cluster 3):**
  - [x] `Exercise.cs` (ExerciseId, LessonId, Title, Description, StarterCode, SolutionCode, OrderIndex, IsDeleted, CreatedAt)
  - [x] `ExerciseTestCase.cs` (TestCaseId, ExerciseId, Input, ExpectedOutput, IsHidden, OrderIndex, CreatedAt)
  - [x] `Hint.cs` (HintId, ExerciseId, HintNumber, Content, CreatedAt)
  - [x] `ExerciseSubmission.cs` (SubmissionId, StudentId, ExerciseId, SubmittedCode, IsCorrect, AiFeedback, SubmittedAt)
- [x] **Assessments (Cluster 4):**
  - [x] `Question.cs` (QuestionId, LessonId, QuestionText, QuestionType, Difficulty, Explanation, IsDeleted, CreatedAt)
  - [x] `AnswerOption.cs` (OptionId, QuestionId, OptionText, IsCorrect, CreatedAt)
  - [x] `Quiz.cs` (QuizId, LessonId, Title, MaxAttempts, ScorePolicy, IsDeleted, CreatedAt)
  - [x] `QuizQuestion.cs` (QuizId, QuestionId, OrderIndex — Composite PK)
  - [x] `QuizAttempt.cs` (AttemptId, StudentId, QuizId, Score, StartedAt, SubmittedAt)
  - [x] `QuizAnswer.cs` (QuizAnswerId, AttemptId, QuestionId, SelectedOptionId, IsCorrect)
  - [x] `MockExam.cs` (ExamId, SubjectId, Title, DurationMinutes, MaxAttempts, ScorePolicy, IsDeleted, CreatedAt)
  - [x] `MockExamQuestion.cs` (ExamId, QuestionId, OrderIndex — Composite PK)
  - [x] `MockExamAttempt.cs` (AttemptId, StudentId, ExamId, Score, StartedAt, SubmittedAt)
  - [x] `MockExamAnswer.cs` (ExamAnswerId, AttemptId, QuestionId, SelectedOptionId, IsCorrect)
- [x] **Progress & Recommendations (Cluster 5):**
  - [x] `Progress.cs` (ProgressId, StudentId, LessonId, Status, CompletionPercentage, LastAccessedAt)
  - [x] `LearningRecommendation.cs` (RecommendationId, StudentId, LessonId, Reason, CreatedAt)
- [x] **Gamification (Cluster 6):**
  - [x] `Badge.cs` (BadgeId, Title, Description, Level, PointsThreshold, CreatedAt)
  - [x] `StudentBadge.cs` (StudentId, BadgeId, EarnedAt — Composite PK)
  - [x] `PointsTransaction.cs` (TransactionId, StudentId, Points, Reason, CreatedAt)
  - [x] `Streak.cs` (StreakId, StudentId, CurrentStreak, LongestStreak, LastLoginDate, UpdatedAt)
- [x] **Community (Cluster 7):**
  - [x] `CommunityPost.cs` (PostId, UserId, LessonId, Title, Content, CreatedAt, UpdatedAt)
  - [x] `CommunityAnswer.cs` (AnswerId, PostId, UserId, Content, IsBestAnswer, CreatedAt)
- [x] **AI (Cluster 8):**
  - [x] `AiInteraction.cs` (InteractionId, StudentId, LessonId, Prompt, Response, CreatedAt)
- [x] **Governance & Audit (Cluster 9):**
  - [x] `ContentRevision.cs` (RevisionId, EntityType, EntityId, ContentSnapshot, AuthorId, Status, CreatedAt)
  - [x] `ContentReview.cs` (ReviewId, RevisionId, ReviewerId, Decision, Comments, ReviewedAt)
  - [x] `AuditLog.cs` (LogId, UserId, Action, Details, CreatedAt)
- [x] **Infrastructure Tables:**
  - [x] `RefreshToken.cs` (TokenId, UserId, TokenHash, IsRevoked, ExpiresAt, CreatedAt)

---

### 0.6 EF Core DbContext & PostgreSQL Configuration (`CodeBac.Infrastructure`)
- [x] Create `Persistence/CodeBacDbContext.cs`
- [x] Configure `NpgsqlDataSourceBuilder` to register all 7 PostgreSQL custom enum types
- [x] Configure Fluent API table mappings for all 37 entities:
  - [x] Set exact table names in UPPERCASE matching Schema V3 (`USERS`, `SUBJECTS`, etc.)
  - [x] Configure composite primary keys (`QuizQuestion`, `MockExamQuestion`, `StudentBadge`, `LessonGlossaryTerm`)
  - [x] Configure cascade delete behaviors
  - [x] Configure unique constraints (`USERS.email`, `PARENT_STUDENT_RELATIONSHIPS.student_id`, `STREAKS.student_id`)
  - [x] Configure check constraint on `HINTS.hint_number` (`hint_number IN (1, 2)`)
- [x] Configure Global Soft-Delete Query Filters on all `ISoftDeletable` entities (`!e.IsDeleted`)
- [x] Set up Neon PostgreSQL connection string with `SslMode=Require;TrustServerCertificate=true;` in `appsettings.json`
- [x] Create and execute initial EF Core migration:
  - [x] `dotnet ef migrations add Initial_37_Domain_Tables --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi`
  - [x] `dotnet ef database update --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi`
- [x] Verify that all 37 tables and custom enums exist in Neon PostgreSQL console

---

### 0.7 Identity, JWT & Middleware Bootstrap (`CodeBac.WebApi` & `Infrastructure`)
- [x] Create `Identity/AppUser.cs` extending `IdentityUser<Guid>`
- [x] Configure Identity in `Program.cs` with password complexity:
  - [x] Minimum 8 characters
  - [x] Require uppercase, lowercase, digit, non-alphanumeric
  - [x] 5 maximum failed access attempts -> 15 min lockout
  - [x] Require confirmed email
- [x] Create `Identity/TokenService.cs`:
  - [x] Implement `GenerateAccessToken(AppUser user)` (30 minutes lifetime, HMAC-SHA256)
  - [x] Implement `GenerateRefreshToken()` (256-bit cryptographically secure string)
  - [x] Implement `HashToken(string rawToken)` (SHA-256 hash storage)
- [x] Create `Middleware/CorrelationIdMiddleware.cs` (injects `X-Correlation-Id` on requests and responses)
- [x] Create `Middleware/ExceptionHandlingMiddleware.cs` (catches uncaught exceptions and formats RFC 7807 Problem Details)
- [x] Configure CORS policy in `Program.cs` (whitelisting Vercel origins, allowing credentials)
- [x] Configure Serilog structured console logging in `Program.cs`

---

### 0.8 Authentication Endpoints Implementation (Task `BE-03` & `BE-04`)
- [x] Create `DTOs/Auth/StudentRegisterDto.cs` and `ParentRegisterDto.cs`
- [x] Create `DTOs/Auth/LoginDto.cs` and `AuthResponseDto.cs`
- [x] Create `Controllers/AuthController.cs`:
  - [x] `POST /api/v1/auth/register/student`:
    - [x] Validates email uniqueness and password complexity
    - [x] Creates `USERS` record with `role = student`
    - [x] Creates `STUDENT_PROFILES` record (`total_points = 0`)
    - [x] Generates unique 8-char `PARENT_LINKING_CODES` record
    - [x] Generates email confirmation token and dispatches email link
    - [x] Returns HTTP 201 Created
  - [x] `POST /api/v1/auth/register/parent`:
    - [x] Validates linking code in `PARENT_LINKING_CODES` where `is_used == false`
    - [x] Creates `USERS` record with `role = parent`
    - [x] Creates `PARENT_STUDENT_RELATIONSHIPS` linking parent to student
    - [x] Marks linking code as `is_used = true` atomically
    - [x] Returns HTTP 201 Created
  - [x] `POST /api/v1/auth/login`:
    - [x] Validates credentials and checks `email_verified == true`
    - [x] Checks `is_active == true` (not banned/suspended)
    - [x] Triggers Cairo timezone login streak update on `STREAKS`
    - [x] Generates 30-min JWT access token
    - [x] Generates 7-day refresh token and sets `HttpOnly; Secure; SameSite=None` cookie
    - [x] Returns HTTP 200 OK
  - [x] `POST /api/v1/auth/refresh`:
    - [x] Reads refresh token from cookie
    - [x] Looks up hash in `refresh_tokens`; validates not expired and not revoked
    - [x] Rotates refresh token (marks old revoked, generates new)
    - [x] Issues new JWT access token and updates cookie
    - [x] Returns HTTP 200 OK
  - [x] `POST /api/v1/auth/logout`:
    - [x] Marks active refresh token as revoked
    - [x] Clears cookie
    - [x] Returns HTTP 204 No Content
  - [x] `POST /api/v1/auth/forgot-password`:
    - [x] Returns HTTP 204 No Content unconditionally (prevent user enumeration)
  - [x] `POST /api/v1/auth/reset-password`:
    - [x] Validates token, updates password, revokes all refresh tokens

---

## 🌟 Phase 1: MVP Core Backend Implementation (Sprints 2–6)

### 1.1 Sprint 2: Curriculum Navigation, Lessons & Glossary (Tasks `BE-05`, `BE-06`, `BE-07`)
- [ ] **Curriculum APIs (Task `BE-05`):**
  - [ ] Create `DTOs/Curriculum/SubjectDto.cs`, `UnitDto.cs`, `LessonSummaryDto.cs`
  - [ ] Create `Controllers/SubjectsController.cs`:
    - [ ] `GET /api/v1/subjects` (returns all textbooks + progress summary for student)
    - [ ] `GET /api/v1/subjects/{id}/units` (returns units with ordered lessons)
- [ ] **Lesson Detail & Progress Engine (Task `BE-06`):**
  - [ ] Create `DTOs/Curriculum/LessonDetailDto.cs` and `ProgressUpdateDto.cs`
  - [ ] Create `Controllers/LessonsController.cs`:
    - [ ] `GET /api/v1/lessons/{id}` (returns lesson Markdown, unlisted video URL, summary)
    - [ ] `PATCH /api/v1/lessons/{id}/progress`:
      - [ ] If lesson has 0 exercises: allow manual marking `completed` $\rightarrow$ award 10 points once
      - [ ] If lesson has exercises: reject manual completion with `409` (exercises required)
      - [ ] Record points in `POINTS_TRANSACTIONS` with reason `"lesson:{id}"`
      - [ ] Update `STUDENT_PROFILES.total_points`
- [ ] **Bilingual Glossary API (Task `BE-07`):**
  - [ ] Create `DTOs/Glossary/GlossaryTermDto.cs`
  - [ ] Create `Controllers/GlossaryController.cs`:
    - [ ] `GET /api/v1/glossary` (supports `?page=1&pageSize=20` and `search` query across Arabic and English)

---

### 1.2 Sprint 3: Code Runner Proxy & Coding Exercises Engine (Tasks `BE-08`, `BE-09`)
- [ ] **Code Runner Interface & Client Proxy (Task `BE-08`):**
  - [ ] Create `Interfaces/ICodeRunner.cs` (`ExecuteAsync(RunRequest) -> RunResult`)
  - [ ] Create `Infrastructure/Services/CodeRunnerClient.cs`:
    - [ ] Implement HTTP client dispatching code to runner
    - [ ] Configure Polly policy: 5.0s timeout and circuit breaker
  - [ ] Create `Controllers/CodeController.cs`:
    - [ ] `POST /api/v1/code/run` (interactive student execution; rate-limited to 10 runs/min)
    - [ ] `GET /api/v1/code/languages` (returns allowed languages list: `["python"]`)
- [ ] **Exercise Evaluation & Grading Engine (Task `BE-09`):**
  - [ ] Create `DTOs/Exercises/ExerciseDetailDto.cs` and `ExerciseSubmissionDto.cs`
  - [ ] Create `Controllers/ExercisesController.cs`:
    - [ ] `GET /api/v1/exercises/{id}` (returns problem statement, constraints, starter code, visible test cases)
    - [ ] `POST /api/v1/exercises/{id}/submit`:
      - [ ] Wrap in serializable database transaction
      - [ ] Count existing attempts in `EXERCISE_SUBMISSIONS`. If $\ge 5$, return `409 SUBMISSION_LIMIT_REACHED`
      - [ ] Query visible and hidden `EXERCISE_TEST_CASES`
      - [ ] Execute code via `ICodeRunner` against all test inputs
      - [ ] Check if 100% test cases passed $\rightarrow$ set `is_correct = true`
      - [ ] Insert record into `EXERCISE_SUBMISSIONS`
      - [ ] If 1st correct submission $\rightarrow$ award 20 points once in `POINTS_TRANSACTIONS` with reason `"exercise:{id}"`
      - [ ] If all exercises in parent lesson are now Solved/Attempted $\rightarrow$ update `PROGRESS` to `completed` and award 10 lesson points
      - [ ] Asynchronously dispatch code to AI Service for review feedback
      - [ ] Return submission result (pass/fail counts for hidden tests; full details for visible)
    - [ ] `GET /api/v1/exercises/{id}/solution`:
      - [ ] Check if student has solved exercise OR has exhausted 5 attempts
      - [ ] If neither, return `403 Forbidden`
      - [ ] If unlocked, return `solution_code`

---

### 1.3 Sprint 4: Quizzes, Weak-Topic Aggregator & Socratic AI Tutor (Tasks `BE-11`, `BE-12`, `BE-13`)
- [ ] **Quiz Assessment Engine (Task `BE-11`):**
  - [ ] Create `DTOs/Assessments/QuizDto.cs` and `QuizSubmissionDto.cs`
  - [ ] Create `Controllers/QuizzesController.cs`:
    - [ ] `GET /api/v1/quizzes/{id}` (returns questions and randomized answer options; hides correct flag)
    - [ ] `POST /api/v1/quizzes/{id}/start`:
      - [ ] Count completed attempts in `QUIZ_ATTEMPTS`. If $\ge 3$, return `409 ATTEMPT_LIMIT_REACHED`
      - [ ] Create new `QUIZ_ATTEMPTS` record and return `attemptId`
    - [ ] `POST /api/v1/quizzes/{id}/submit`:
      - [ ] Grade student answers against `ANSWER_OPTIONS.is_correct`
      - [ ] Save individual answers to `QUIZ_ANSWERS`
      - [ ] Compute score based on `score_policy` (`Highest` vs `Latest`)
      - [ ] Award 5 points per correct answer once in `POINTS_TRANSACTIONS`
      - [ ] Return detailed diagnostic feedback with question explanations
- [ ] **Weak-Topic SQL Diagnostic Calculator (Task `BE-12`):**
  - [ ] Implement `WeakTopicService.cs`:
    - [ ] Write SQL grouping query on `QUIZ_ANSWERS` grouped by `Lesson` and `Unit`
    - [ ] Calculate error rate: `incorrect_count / total_questions`
    - [ ] Filter topics where error rate $> 0.40$ (40%)
  - [ ] Expose `GET /api/v1/progress/weak-topics`
- [ ] **FastAPI AI Service Proxy (Task `BE-13`):**
  - [ ] Create `Interfaces/IAiServiceClient.cs`
  - [ ] Create `Infrastructure/Services/AiServiceClient.cs`:
    - [ ] Configure `HttpClient` with `X-Internal-Key` header
    - [ ] Configure Polly 10.0s timeout and circuit breaker
    - [ ] Implement fallback returning graceful degradation message if AI service is down
  - [ ] Create `Controllers/AiController.cs`:
    - [ ] `POST /api/v1/ai/tutor`:
      - [ ] Extract student query
      - [ ] Fetch student's current weak topics from `WeakTopicService`
      - [ ] Fetch recent chat messages from `AI_INTERACTIONS`
      - [ ] Dispatch request to FastAPI `/internal/v1/tutor`
      - [ ] Log prompt and response in `AI_INTERACTIONS` table
      - [ ] Return Socratic answer with textbook citation links

---

### 1.4 Sprint 5: Hints, Friendly Errors & Student Analytics Dashboard (Tasks `BE-10`, `BE-14`)
- [ ] **Socratic Hint Allocator (Task `BE-10`):**
  - [ ] In `ExercisesController.cs`:
    - [ ] `POST /api/v1/exercises/{id}/hints`:
      - [ ] Count previous hints requested for this exercise
      - [ ] If count == 0 $\rightarrow$ return Hint 1 (conceptual nudge)
      - [ ] If count == 1 $\rightarrow$ return Hint 2 (structural pseudo-code)
      - [ ] If count $\ge 2 \rightarrow$ return `409 HINT_LIMIT_REACHED`
      - [ ] Log hint consumption in `AI_INTERACTIONS`
- [ ] **Student Analytics Dashboard Aggregator (Task `BE-14`):**
  - [ ] Create `DTOs/Progress/StudentDashboardDto.cs`
  - [ ] Create `Controllers/UsersController.cs`:
    - [ ] `GET /api/v1/users/me/dashboard`:
      - [ ] Total points from `STUDENT_PROFILES`
      - [ ] Current badge from `STUDENT_BADGES`
      - [ ] Current & longest streak from `STREAKS`
      - [ ] Aggregate curriculum completion percentages from `PROGRESS`
      - [ ] Active weak topics list from `WeakTopicService`
      - [ ] Return single unified JSON payload in $< 400$ ms
    - [ ] `GET /api/v1/users/me` (returns user profile info)
    - [ ] `PUT /api/v1/users/profile` (updates full name, optional gender, leaderboard opt-in)
    - [ ] `GET /api/v1/users/me/linking-code` (displays student's Parent Linking Code)

---

### 1.5 Sprint 6: MVP Seed Data, Load Testing & Pilot Support
- [ ] **Curriculum Seed Scripts:**
  - [ ] Write EF Core seed script loading all 13 Secondary 1 units, lessons, exercises, test cases, and quiz questions into PostgreSQL
- [ ] **Automated Testing & Security Audit:**
  - [ ] Run xUnit unit tests verifying attempt limits, points deduplication, and streak boundaries
  - [ ] Run API contract tests verifying RFC 7807 Problem Details schemas on all error paths
  - [ ] Run integration tests with Testcontainers asserting transaction rollbacks on failure
- [ ] **Performance & Connection Tuning:**
  - [ ] Tune Npgsql connection pool (`MaxPoolSize=20;MinPoolSize=2;ConnectionIdleLifetime=15;`) for Neon PostgreSQL free tier
  - [ ] Verify P95 API response times $< 1.0$ s under k6 load tests
- [ ] **Pilot Deployment:**
  - [ ] Deploy `CodeBac.WebApi` to Render Free Web Service
  - [ ] Verify CORS connectivity with Vercel frontend
  - [ ] Support live student pilot testing and resolve any blocker bugs

---

## 📈 Phase 2: Growth Release Implementation (Sprints 7–12)

### 2.1 Sprint 7 & 8: Timed Mock Exams & Gamification Points (Task `BE-15`)
- [ ] **Timed Mock Exam Engine (Task `BE-15`):**
  - [ ] Create `DTOs/Assessments/MockExamDto.cs`
  - [ ] Create `Controllers/MockExamsController.cs`:
    - [ ] `GET /api/v1/mock-exams` (lists published mock exams for subject)
    - [ ] `POST /api/v1/mock-exams/{id}/start`:
      - [ ] Check attempt count $< 3$
      - [ ] Record `started_at = NOW()`
      - [ ] Return `attemptId` and `duration_minutes`
    - [ ] `POST /api/v1/mock-exams/{id}/submit`:
      - [ ] Check if `NOW() > started_at + duration_minutes + 1 min grace`
      - [ ] If expired, mark attempt closed and return `409 ATTEMPT_EXPIRED`
      - [ ] Grade answers, apply `Highest`/`Latest` score policy, award 5 points per correct answer once
- [ ] **Auto-Sealing Background Worker:**
  - [ ] Implement `BackgroundJobs/MockExamExpirationWorker.cs` (`IHostedService`)
  - [ ] Periodically (every 2 minutes) queries `MOCK_EXAM_ATTEMPTS` where `submitted_at IS NULL` and deadline passed
  - [ ] Auto-submits and grades open attempts to prevent timer bypass

---

### 2.2 Sprint 9 & 10: Streaks, Leaderboards & Parent Portal (Tasks `BE-16`, `BE-17`)
- [ ] **Cairo Timezone Streaks & Milestone Badges (Task `BE-16`):**
  - [ ] Implement `GamificationService.cs`:
    - [ ] Convert UTC login time to `Egypt Standard Time` (UTC+2 / UTC+3)
    - [ ] Compare `LastLoginDate` with current Cairo date:
      - [ ] Same day: do nothing
      - [ ] Consecutive day: `CurrentStreak++` (update `LongestStreak` if higher)
      - [ ] Gap $> 1$ day: reset `CurrentStreak = 1`
    - [ ] Implement `CheckMilestoneBadgesAsync(studentId, totalPoints)`:
      - [ ] Bronze at 100 points
      - [ ] Silver at 500 points
      - [ ] Gold at 1,500 points
      - [ ] Platinum at 3,000 points
      - [ ] Insert newly earned badges into `STUDENT_BADGES`
- [ ] **Dual Platform-Wide Leaderboards:**
  - [ ] Create `Controllers/GamificationController.cs`:
    - [ ] `GET /api/v1/gamification/leaderboard?type=alltime`:
      - [ ] Query top students from `STUDENT_PROFILES` where `leaderboard_opt_in == true`
      - [ ] Return rank, user full name, total points, and badge level
    - [ ] `GET /api/v1/gamification/leaderboard?type=weekly`:
      - [ ] Calculate start of week: most recent Saturday 00:00:00 Cairo time
      - [ ] Aggregate points from `POINTS_TRANSACTIONS` where `created_at >= weekStart`
      - [ ] Return weekly rankings (resets every Saturday 00:00 Cairo time)
- [ ] **Read-Only Parent Portal (Task `BE-17`):**
  - [ ] Create `Controllers/ParentController.cs` with `[Authorize(Roles = "parent")]`:
    - [ ] `GET /api/v1/parent/students`:
      - [ ] Query `PARENT_STUDENT_RELATIONSHIPS` where `parent_id == currentUserId`
      - [ ] Return list of linked student profiles
    - [ ] `GET /api/v1/parent/students/{studentId}/progress`:
      - [ ] Verify caller is linked to `studentId` in `PARENT_STUDENT_RELATIONSHIPS`
      - [ ] If NOT linked, return `404 Not Found` (no ID probing)
      - [ ] Return read-only progress summary (completed lessons, quiz scores, weak topics, active streak)

---

### 2.3 Sprint 11 & 12: Content Governance, Reviewer Approvals & Final Defense (Task `BE-18`)
- [ ] **Content Revision Snapshot Pipeline (Task `BE-18`):**
  - [ ] Create `DTOs/Review/RevisionDto.cs`
  - [ ] Create `Controllers/ReviewController.cs` with `[Authorize(Roles = "reviewer")]`:
    - [ ] `GET /api/v1/review/revisions` (lists revisions with `status == pending_review`)
    - [ ] `GET /api/v1/review/revisions/{id}` (returns full JSON snapshot content diff)
    - [ ] `POST /api/v1/review/revisions/{id}/approve`:
      - [ ] Wrap in ACID transaction
      - [ ] Deserialize `content_snapshot` JSON
      - [ ] Apply changes to live table (`LESSONS`, `EXERCISES`, or `QUESTIONS`)
      - [ ] Update `CONTENT_REVISIONS.status = approved`
      - [ ] Create record in `CONTENT_REVIEWS` (`decision = approved`)
      - [ ] Create record in `AUDIT_LOGS` (`action = REVISION_APPROVED`)
      - [ ] Notify AI Service to re-index lesson vectors in pgvector
    - [ ] `POST /api/v1/review/revisions/{id}/reject`:
      - [ ] Update status to `rejected`
      - [ ] Create record in `CONTENT_REVIEWS` with reviewer comments
- [ ] **Admin Moderation & AI Question Pipeline:**
  - [ ] Create `Controllers/AdminController.cs` with `[Authorize(Roles = "admin")]`:
    - [ ] `GET /api/v1/admin/users` (paginated users list)
    - [ ] `PATCH /api/v1/admin/users/{id}/status` (suspend/activate account)
    - [ ] `DELETE /api/v1/admin/community/posts/{id}` (hard delete post and cascade answers)
    - [ ] `POST /api/v1/admin/ai/generate-questions`:
      - [ ] Dispatches request to FastAPI AI service
      - [ ] Stores generated questions in `CONTENT_REVISIONS` with `status = pending_review`
- [ ] **Final Graduation Defense Preparation:**
  - [ ] Run full automated test suite (unit + integration + API contract tests)
  - [ ] Export final database migration script: `dotnet ef migrations script -o codebac_final_schema.sql`
  - [ ] Re-export and verify `openapi.json` for Swagger UI
  - [ ] Prepare live demo scenarios for the graduation evaluation committee

---

## 📊 Summary Completion Tracker

| Phase | Tasks Included | Status |
| :--- | :--- | :---: |
| **Phase 0: Foundation (Sprint 1)** | Solution, DbContext, 37 Entities, Identity, JWT, Linking Code | ✅ [ 100% ] |
| **Phase 1: MVP Core (Sprints 2–6)** | Curriculum, Lessons, Runner Proxy, Exercises, Quizzes, AI Tutor, Dashboard | ⬜ [ 0% ] |
| **Phase 2: Growth (Sprints 7–12)** | Mock Exams, Gamification, Streaks, Parent Portal, Content Governance | ⬜ [ 0% ] |

*Check off each box as you complete the step. Keep this file pinned in your IDE!*

