using System.Data;
using System.Text;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/exercises")]
[Authorize]
public class ExercisesController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly ICodeRunner _codeRunner;
    private readonly IAiFeedbackQueue _aiFeedbackQueue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPointsService _points;
    private readonly ILessonCompletionService _lessonCompletion;
    private readonly IHintService _hintService;
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<ExercisesController> _logger;

    public ExercisesController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        ICodeRunner codeRunner,
        IAiFeedbackQueue aiFeedbackQueue,
        IServiceScopeFactory scopeFactory,
        IPointsService points,
        ILessonCompletionService lessonCompletion,
        IHintService hintService,
        IIdempotencyService idempotency,
        ILogger<ExercisesController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _codeRunner = codeRunner;
        _aiFeedbackQueue = aiFeedbackQueue;
        _scopeFactory = scopeFactory;
        _points = points;
        _lessonCompletion = lessonCompletion;
        _hintService = hintService;
        _idempotency = idempotency;
        _logger = logger;
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ExerciseDetailDto>> GetExercise(Guid id, CancellationToken ct)
    {
        var studentId = RequireStudentId();

        var exercise = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .Include(e => e.TestCases.Where(tc => !tc.IsHidden))
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        if (exercise == null)
        {
            throw new NotFoundException("Exercise", id);
        }

        var submissions = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId && s.ExerciseId == id)
            .ToListAsync(ct);

        int used = submissions.Count(s => s.AttemptNumber != null);
        int remaining = Math.Max(0, Exercise.MaxAttempts - used);
        var state = Exercise.DeriveState(submissions);

        int hintsUsed = await _hintService.GetHintsUsedCountAsync(studentId, id, ct);

        var visibleTestCases = exercise.TestCases
            .OrderBy(tc => tc.OrderIndex)
            .Select(tc => new VisibleTestCaseDto(tc.Id, tc.Input, tc.ExpectedOutput, tc.OrderIndex))
            .ToList();

        return Ok(new ExerciseDetailDto(
            ExerciseId: exercise.Id,
            LessonId: exercise.LessonId,
            Title: exercise.Title,
            Description: exercise.Description,
            StarterCode: exercise.StarterCode,
            OrderIndex: exercise.OrderIndex,
            SubmissionsUsed: used,
            SubmissionsRemaining: remaining,
            IsSolved: state == ExerciseState.Solved,
            TestCases: visibleTestCases,
            Difficulty: exercise.Difficulty,
            Status: state.ToString(),
            HintsUsed: hintsUsed
        ));
    }

    [HttpGet("{id:guid}/solution")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<ReferenceSolutionDto>> GetSolution(Guid id, CancellationToken ct)
    {
        var studentId = RequireStudentId();

        var exercise = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        if (exercise == null)
        {
            throw new NotFoundException("Exercise", id);
        }

        var submissions = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId && s.ExerciseId == id)
            .ToListAsync(ct);

        var state = Exercise.DeriveState(submissions);
        if (!Exercise.IsSolutionUnlocked(state))
        {
            throw new ForbiddenException("Reference solution is locked until exercise is solved or 5 attempts are consumed.");
        }

        return Ok(new ReferenceSolutionDto(exercise.Id, exercise.SolutionCode));
    }

    // GET /api/v1/exercises/{id}/submissions?page=1&pageSize=20
    [HttpGet("{id:guid}/submissions")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<PagedResult<SubmissionHistoryItemDto>>> GetSubmissions(
        Guid id,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);
        var studentId = RequireStudentId();

        var exerciseExists = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(e => e.Id == id, ct);

        if (!exerciseExists)
        {
            throw new NotFoundException("Exercise", id);
        }

        var history = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId && s.ExerciseId == id)
            .OrderByDescending(s => s.SubmittedAt)
            .ThenByDescending(s => s.Id)
            .Select(s => new SubmissionHistoryItemDto(
                s.Id,
                s.ExerciseId,
                s.AttemptNumber,
                s.Status.ToString(),
                s.IsCorrect,
                s.SubmittedCode,
                s.AiFeedback == ExerciseSubmission.AiFeedbackPending
                    || s.AiFeedback == ExerciseSubmission.AiFeedbackProcessing
                    ? "pending"
                    : string.IsNullOrWhiteSpace(s.AiFeedback)
                        || s.AiFeedback == ExerciseSubmission.AiFeedbackUnavailable
                        ? "unavailable"
                        : "available",
                s.SubmittedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(history);
    }

    // GET /api/v1/exercises/{id}/submissions/{submissionId}
    [HttpGet("{id:guid}/submissions/{submissionId:guid}")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<SubmissionHistoryItemDto>> GetSubmission(
        Guid id,
        Guid submissionId,
        CancellationToken ct = default)
    {
        var studentId = RequireStudentId();

        var exerciseExists = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(e => e.Id == id, ct);

        if (!exerciseExists)
        {
            throw new NotFoundException("Exercise", id);
        }

        var submission = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.Id == submissionId && s.ExerciseId == id && s.StudentId == studentId)
            .FirstOrDefaultAsync(ct);

        if (submission is null)
        {
            throw new NotFoundException("Submission", submissionId);
        }

        return Ok(new SubmissionHistoryItemDto(
            submission.Id,
            submission.ExerciseId,
            submission.AttemptNumber,
            submission.Status.ToString(),
            submission.IsCorrect,
            submission.SubmittedCode,
            submission.GetReviewState(),
            submission.SubmittedAt));
    }

    // GET /api/v1/exercises/{id}/submissions/{submissionId}/review
    [HttpGet("{id:guid}/submissions/{submissionId:guid}/review")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<SubmissionReviewDto>> GetSubmissionReview(
        Guid id,
        Guid submissionId,
        CancellationToken ct = default)
    {
        var studentId = RequireStudentId();

        var exerciseExists = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(e => e.Id == id, ct);

        if (!exerciseExists)
        {
            throw new NotFoundException("Exercise", id);
        }

        var row = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.Id == submissionId && s.ExerciseId == id && s.StudentId == studentId)
            .Select(s => new { s.Id, s.ExerciseId, s.AiFeedback })
            .FirstOrDefaultAsync(ct);

        if (row is null)
        {
            throw new NotFoundException("Submission", submissionId);
        }

        var state = ExerciseSubmission.GetReviewState(row.AiFeedback);
        var decoded = state == "available"
            ? CodeReviewFeedbackCodec.Parse(row.AiFeedback)
            : null;
        return Ok(new SubmissionReviewDto(
            row.Id,
            row.ExerciseId,
            state,
            decoded?.Feedback,
            decoded?.LooksCorrect,
            decoded?.Suggestions,
            decoded?.SyntaxError));
    }

    // POST /api/v1/exercises/{id}/submissions/{submissionId}/review
    // On-demand AI review for an incorrect submission: guarded by the shared AI rate-limit
    // policy, single-flight DB conditional update, and worker retry cap. Repeated requests
    // return the existing review state without triggering another LLM call.
    [HttpPost("{id:guid}/submissions/{submissionId:guid}/review")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("ai")]
    public async Task<ActionResult<SubmissionReviewDto>> RequestSubmissionReview(
        Guid id,
        Guid submissionId,
        CancellationToken ct = default)
    {
        var studentId = RequireStudentId();

        var exerciseExists = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(e => e.Id == id, ct);

        if (!exerciseExists)
        {
            throw new NotFoundException("Exercise", id);
        }

        var requested = await _db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE ""EXERCISE_SUBMISSIONS""
            SET ai_feedback = {ExerciseSubmission.AiFeedbackPending}
            WHERE submission_id = {submissionId}
              AND student_id = {studentId}
              AND exercise_id = {id}
              AND status = 'Completed'
              AND is_correct = FALSE
              AND ai_feedback IS NULL
              AND ai_retry_count < {ExerciseSubmission.MaxAiRetries}", ct);

        if (requested > 0)
        {
            // Enqueue only after the conditional update commits so duplicate/concurrent
            // requests (which affect 0 rows) never enqueue a second job.
            _aiFeedbackQueue.Enqueue(submissionId);
        }

        var row = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.Id == submissionId && s.ExerciseId == id && s.StudentId == studentId)
            .Select(s => new { s.Id, s.ExerciseId, s.AiFeedback })
            .FirstOrDefaultAsync(ct);

        if (row is null)
        {
            throw new NotFoundException("Submission", submissionId);
        }

        var state = ExerciseSubmission.GetReviewState(row.AiFeedback);
        var decoded = state == "available"
            ? CodeReviewFeedbackCodec.Parse(row.AiFeedback)
            : null;
        return Ok(new SubmissionReviewDto(
            row.Id,
            row.ExerciseId,
            state,
            decoded?.Feedback,
            decoded?.LooksCorrect,
            decoded?.Suggestions,
            decoded?.SyntaxError));
    }

    // POST /api/v1/exercises/{id}/hints
    [HttpPost("{id:guid}/hints")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("ai")]
    public async Task<ActionResult<HintResponseDto>> RequestHint(Guid id, CancellationToken ct)
    {
        var studentId = RequireStudentId();
        var idempotencyKey = this.ExtractIdempotencyKey();

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"exercise-hint:{studentId}:{id}",
            requestPayload: null,
            successStatusCode: StatusCodes.Status200OK,
            action: token => _hintService.RequestHintAsync(studentId, id, idempotencyKey, token),
            ct);
    }

    private Guid RequireStudentId() =>
        _currentUser.UserId == Guid.Empty
            ? throw new ForbiddenException("Invalid student identity.")
            : _currentUser.UserId;

    [HttpPost("{id:guid}/submit")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("code-run")]
    public async Task<ActionResult<SubmissionResultDto>> SubmitExercise(Guid id, [FromBody] SubmitExerciseRequest request, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"exercise-submit:{studentId}:{id}",
            requestPayload: request,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteExerciseSubmissionAsync(id, studentId, request, token),
            ct);
    }

    private async Task<SubmissionResultDto> ExecuteExerciseSubmissionAsync(
        Guid id,
        Guid studentId,
        SubmitExerciseRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            throw new AppException("Submitted code cannot be empty.", "INVALID_CODE", 400);
        }

        const int maxCodeBytes = 64 * 1024;
        if (Encoding.UTF8.GetByteCount(request.Code) > maxCodeBytes)
        {
            throw new AppException("Submitted code cannot exceed 64 KB.", ErrorCodes.InvalidCode, 400);
        }

        var exerciseExists = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(e => e.Id == id, ct);

        if (!exerciseExists)
        {
            throw new NotFoundException("Exercise", id);
        }

        var submissionId = Guid.NewGuid();
        var leaseToken = Guid.NewGuid();
        var leaseUntil = DateTime.UtcNow.AddSeconds(15);

        // ══════════════════════════════════════════════════════════════════════
        // STAGE 1: Lease Acquisition Transaction (< 5 ms)
        // ══════════════════════════════════════════════════════════════════════
        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.AcquireAdvisoryLockAsync($"sub:{studentId}:{id}", ct);

            var consumedCount = await _db.ExerciseSubmissions
                .CountAsync(s => s.StudentId == studentId && s.ExerciseId == id && s.AttemptNumber != null, ct);

            var activeReservations = await _db.ExerciseSubmissions
                .CountAsync(s => s.StudentId == studentId && s.ExerciseId == id && s.Status == SubmissionStatus.Pending && s.LeaseUntil > DateTime.UtcNow, ct);

            if (consumedCount + activeReservations >= Exercise.MaxAttempts)
            {
                throw new ConflictException(
                    "Maximum 5 attempts reached for this exercise.",
                    ErrorCodes.AttemptLimitReached);
            }

            var pendingSubmission = new ExerciseSubmission
            {
                Id = submissionId,
                StudentId = studentId,
                ExerciseId = id,
                SubmittedCode = request.Code,
                Status = SubmissionStatus.Pending,
                AttemptNumber = null,
                IsCorrect = false,
                LeaseToken = leaseToken,
                LeaseUntil = leaseUntil,
                LeaseHeartbeatAt = DateTime.UtcNow,
                SubmittedAt = DateTime.UtcNow
            };

            _db.ExerciseSubmissions.Add(pendingSubmission);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // ══════════════════════════════════════════════════════════════════════
        // STAGE 2: Code Execution with Background Heartbeat Lease Renewal
        // ══════════════════════════════════════════════════════════════════════
        var testCases = await _db.ExerciseTestCases
            .AsNoTracking()
            .Where(tc => tc.ExerciseId == id)
            .OrderBy(tc => tc.OrderIndex)
            .Take(50)
            .ToListAsync(ct);

        using var heartbeatCts = new CancellationTokenSource();
        var heartbeatTask = Task.Run(async () =>
        {
            using var periodicTimer = new PeriodicTimer(TimeSpan.FromSeconds(6));
            while (!heartbeatCts.Token.IsCancellationRequested)
            {
                try
                {
                    if (!await periodicTimer.WaitForNextTickAsync(heartbeatCts.Token)) break;

                    using var hbScope = _scopeFactory.CreateScope();
                    var hbDb = hbScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
                    var rowsRenewed = await hbDb.Database.ExecuteSqlInterpolatedAsync($@"
                        UPDATE ""EXERCISE_SUBMISSIONS""
                        SET lease_until = NOW() + INTERVAL '15 seconds', lease_heartbeat_at = NOW()
                        WHERE submission_id = {submissionId} AND lease_token = {leaseToken} AND status = 'Pending' AND lease_until > NOW();", heartbeatCts.Token);

                    if (rowsRenewed == 0)
                    {
                        heartbeatCts.Cancel();
                        break;
                    }
                }
                catch { break; }
            }
        }, heartbeatCts.Token);

        var testCaseResults = new List<TestCaseResultDto>();
        var finalStatus = SubmissionStatus.Completed;
        ServiceUnavailableException? runnerFailure = null;
        bool allPassed = true;

        var executionBudget = TimeSpan.FromSeconds(30);
        var executionStart = DateTime.UtcNow;

        try
        {
            foreach (var tc in testCases)
            {
                if (DateTime.UtcNow - executionStart > executionBudget)
                {
                    finalStatus = SubmissionStatus.TimedOut;
                    allPassed = false;
                    break;
                }
                var runReq = new RunRequest(
                    Language: "python",
                    Code: request.Code,
                    Stdin: tc.Input,
                    TimeoutSeconds: 5
                );

                RunResult runRes;
                try
                {
                    runRes = await _codeRunner.ExecuteAsync(runReq, ct);
                }
                catch (ServiceUnavailableException ex) when (ex.ErrorCode == ErrorCodes.RunnerTimeout)
                {
                    runnerFailure = ex;
                    finalStatus = SubmissionStatus.ExecutionError;
                    allPassed = false;
                    break;
                }
                catch (ServiceUnavailableException ex)
                {
                    runnerFailure = ex;
                    finalStatus = SubmissionStatus.Failed;
                    allPassed = false;
                    break;
                }

                if (runRes.ExecutionStatus == "TimeLimitExceeded" || runRes.ExitCode == 124)
                {
                    finalStatus = SubmissionStatus.TimedOut;
                    allPassed = false;
                    testCaseResults.Add(new TestCaseResultDto(
                        TestCaseId: tc.Id,
                        Passed: false,
                        ExecutionStatus: "TimeLimitExceeded",
                        ActualOutput: tc.IsHidden ? null : runRes.Stdout,
                        ExpectedOutput: tc.IsHidden ? null : tc.ExpectedOutput,
                        Error: tc.IsHidden ? null : runRes.Stderr,
                        ExecutionTimeMs: runRes.ExecutionTimeMs,
                        IsHidden: tc.IsHidden
                    ));
                    break;
                }

                if (!runRes.Success)
                {
                    allPassed = false;
                    testCaseResults.Add(new TestCaseResultDto(
                        TestCaseId: tc.Id,
                        Passed: false,
                        ExecutionStatus: runRes.ExecutionStatus,
                        ActualOutput: tc.IsHidden ? null : runRes.Stdout,
                        ExpectedOutput: tc.IsHidden ? null : tc.ExpectedOutput,
                        Error: tc.IsHidden ? null : runRes.Stderr,
                        ExecutionTimeMs: runRes.ExecutionTimeMs,
                        IsHidden: tc.IsHidden
                    ));
                    continue;
                }

                var actualTrimmed = runRes.Stdout.TrimEnd('\r', '\n');
                var expectedTrimmed = tc.ExpectedOutput.TrimEnd('\r', '\n');
                bool passed = string.Equals(actualTrimmed, expectedTrimmed, StringComparison.Ordinal);

                if (!passed) allPassed = false;

                testCaseResults.Add(new TestCaseResultDto(
                    TestCaseId: tc.Id,
                    Passed: passed,
                    ExecutionStatus: "Success",
                    ActualOutput: tc.IsHidden ? null : runRes.Stdout,
                    ExpectedOutput: tc.IsHidden ? null : tc.ExpectedOutput,
                    Error: null,
                    ExecutionTimeMs: runRes.ExecutionTimeMs,
                    IsHidden: tc.IsHidden
                ));
            }
        }
        finally
        {
            heartbeatCts.Cancel();
            try { await heartbeatTask; } catch { /* Ignore cancellation */ }
        }

        // ══════════════════════════════════════════════════════════════════════
        // STAGE 3: 4-Tier Finalization Idempotency State Machine
        // ══════════════════════════════════════════════════════════════════════
        int pointsAwarded = 0;
        int? assignedAttempt = null;
        int remainingAttempts;
        ExerciseState exerciseState;

        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.AcquireAdvisoryLockAsync($"sub:{studentId}:{id}", ct);

            var sub = await _db.ExerciseSubmissions.FirstOrDefaultAsync(s => s.Id == submissionId, ct);
            if (sub == null)
            {
                throw new NotFoundException("ExerciseSubmission", submissionId);
            }

            // Tier B (Duplicate Retry)
            if (sub.Status != SubmissionStatus.Pending)
            {
                await tx.RollbackAsync(ct);
                var storedSubmissions = await _db.ExerciseSubmissions
                    .AsNoTracking()
                    .Where(s => s.StudentId == studentId && s.ExerciseId == id)
                    .ToListAsync(ct);
                var storedConsumed = storedSubmissions.Count(s => s.AttemptNumber != null);
                var storedRemaining = Math.Max(0, Exercise.MaxAttempts - storedConsumed);
                return new SubmissionResultDto(
                    SubmissionId: sub.Id,
                    AttemptNumber: sub.AttemptNumber,
                    Status: sub.Status.ToString(),
                    IsCorrect: sub.IsCorrect,
                    PointsAwarded: 0,
                    SubmissionsRemaining: storedRemaining,
                    TestCaseResults: testCaseResults,
                    ExerciseStatus: Exercise.DeriveState(storedSubmissions).ToString()
                );
            }

            // Tier C (Stale Reclaimed Execution)
            if (sub.LeaseToken != leaseToken || sub.LeaseUntil <= DateTime.UtcNow)
            {
                await tx.RollbackAsync(ct);
                throw new ConflictException("Submission lease expired and was reclaimed.", "SUBMISSION_LEASE_EXPIRED");
            }

            var priorConsumed = await _db.ExerciseSubmissions
                .CountAsync(s => s.StudentId == studentId && s.ExerciseId == id && s.AttemptNumber != null && s.Id != submissionId, ct);

            var priorHasCorrect = await _db.ExerciseSubmissions
                .AnyAsync(s => s.StudentId == studentId && s.ExerciseId == id && s.AttemptNumber != null && s.IsCorrect && s.Id != submissionId, ct);

            if (finalStatus == SubmissionStatus.Failed || finalStatus == SubmissionStatus.ExecutionError)
            {
                // Infrastructure failure: Refund student quota and propagate 503
                sub.Status = finalStatus;
                sub.AttemptNumber = null;
                sub.LeaseToken = null;
                sub.LeaseUntil = null;
                sub.LeaseHeartbeatAt = null;
                sub.IsCorrect = false;

                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                _logger.LogWarning(
                    "Exercise attempt {Event}: submission {SubmissionId} for student {StudentId} on exercise {ExerciseId} refunded due to {Status}.",
                    "refunded",
                    submissionId,
                    studentId,
                    id,
                    finalStatus);

                throw runnerFailure ?? new ServiceUnavailableException(
                    "Execution engine unavailable.",
                    ErrorCodes.RunnerUnavailable);
            }

            // Tier D (Quota Conflict)
            if (priorConsumed >= Exercise.MaxAttempts)
            {
                sub.Status = SubmissionStatus.ExecutionError;
                sub.AttemptNumber = null;
                sub.LeaseToken = null;
                sub.LeaseUntil = null;
                sub.LeaseHeartbeatAt = null;

                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                throw new ConflictException(
                    "Maximum 5 attempts reached for this exercise.",
                    ErrorCodes.AttemptLimitReached);
            }

            // Tier A (Normal Assignment)
            var now = DateTime.UtcNow;
            assignedAttempt = priorConsumed + 1;
            sub.AttemptNumber = assignedAttempt;
            sub.Status = finalStatus;
            sub.IsCorrect = (finalStatus == SubmissionStatus.Completed && allPassed);
            sub.LeaseToken = null;
            sub.LeaseUntil = null;
            sub.LeaseHeartbeatAt = null;
            exerciseState = Exercise.DeriveState(assignedAttempt.Value, priorHasCorrect || sub.IsCorrect);

            var shouldRequestAiReview = sub.ShouldRequestAiReview();
            if (shouldRequestAiReview)
            {
                sub.AiFeedback = ExerciseSubmission.AiFeedbackPending;
            }

            await _db.SaveChangesAsync(ct);

            if (sub.IsCorrect)
            {
                pointsAwarded = await _points.AwardOnceAsync(
                    studentId,
                    PointsConstants.ExerciseSolvedPoints,
                    PointsConstants.ExerciseSolvedReason(id),
                    now,
                    ct);
            }

            var lessonResult = await _lessonCompletion.SyncAfterExerciseSubmissionAsync(studentId, id, now, ct);

            await tx.CommitAsync(ct);

            if (pointsAwarded > 0)
            {
                PointsService.LogAwarded(_logger, studentId, pointsAwarded, "exercise_submission");
            }

            if (lessonResult is { PointsAwarded: > 0 })
            {
                PointsService.LogAwarded(_logger, studentId, lessonResult.PointsAwarded, "lesson_completion");
            }

            _logger.LogInformation(
                "Exercise attempt {Event}: submission {SubmissionId} attempt {AttemptNumber} for student {StudentId} on exercise {ExerciseId} status {Status} isCorrect {IsCorrect} points {PointsAwarded}.",
                "submitted",
                submissionId,
                assignedAttempt,
                studentId,
                id,
                finalStatus,
                sub.IsCorrect,
                pointsAwarded);

            if (shouldRequestAiReview)
            {
                // Enqueue only after commit so the worker can immediately claim the row.
                _aiFeedbackQueue.Enqueue(submissionId);
            }
        }

        remainingAttempts = Math.Max(0, Exercise.MaxAttempts - (assignedAttempt ?? 0));
        return new SubmissionResultDto(
            SubmissionId: submissionId,
            AttemptNumber: assignedAttempt,
            Status: finalStatus.ToString(),
            IsCorrect: finalStatus == SubmissionStatus.Completed && allPassed,
            PointsAwarded: pointsAwarded,
            SubmissionsRemaining: remainingAttempts,
            TestCaseResults: testCaseResults,
            ExerciseStatus: exerciseState.ToString()
        );
    }
}
