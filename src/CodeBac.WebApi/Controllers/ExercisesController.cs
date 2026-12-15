using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Extensions;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<ExercisesController> _logger;

    public ExercisesController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        ICodeRunner codeRunner,
        IAiFeedbackQueue aiFeedbackQueue,
        IServiceScopeFactory scopeFactory,
        IIdempotencyService idempotency,
        ILogger<ExercisesController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _codeRunner = codeRunner;
        _aiFeedbackQueue = aiFeedbackQueue;
        _scopeFactory = scopeFactory;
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

        int hintsUsed = await _db.AiInteractions
            .AsNoTracking()
            .CountAsync(i => i.StudentId == studentId && i.Prompt == HintRequestPrompt(id), ct);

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

    // POST /api/v1/exercises/{id}/hints
    // Socratic hint allocator (Task BE-10): hint 1 on first request, hint 2 on the second,
    // 409 afterwards. Consumption is logged in AI_INTERACTIONS and drives the counter.
    [HttpPost("{id:guid}/hints")]
    public async Task<ActionResult<HintResponseDto>> RequestHint(Guid id, CancellationToken ct)
    {
        const int MaxHints = 2;

        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        var exercise = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        if (exercise == null)
        {
            throw new NotFoundException("Exercise", id);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // Advisory lock keeps concurrent hint requests from both consuming hint slot N.
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('hint:' || {studentId} || ':' || {id}));", ct);

        var consumed = await _db.AiInteractions
            .CountAsync(i => i.StudentId == studentId && i.Prompt == HintRequestPrompt(id), ct);

        if (consumed >= MaxHints)
        {
            throw new ConflictException(
                $"Maximum {MaxHints} hints reached for this exercise.",
                "HINT_LIMIT_REACHED",
                new Dictionary<string, object?> { ["hintsUsed"] = consumed, ["maxHints"] = MaxHints });
        }

        var nextNumber = consumed + 1;
        var hint = await _db.Hints
            .AsNoTracking()
            .FirstOrDefaultAsync(h => h.ExerciseId == id && h.HintNumber == nextNumber, ct);

        if (hint == null)
        {
            throw new NotFoundException("Hint", $"{id}#{nextNumber}");
        }

        _db.AiInteractions.Add(new AiInteraction
        {
            StudentId = studentId,
            LessonId = exercise.LessonId,
            Prompt = HintRequestPrompt(id),
            Response = hint.Content,
            CreatedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Ok(new HintResponseDto(nextNumber, hint.Content, MaxHints - nextNumber));
    }

    private Guid RequireStudentId() =>
        _currentUser.UserId == Guid.Empty
            ? throw new ForbiddenException("Invalid student identity.")
            : _currentUser.UserId;

    private static string HintRequestPrompt(Guid exerciseId) => $"HINT_REQUEST:{exerciseId}";

    [HttpPost("{id:guid}/submit")]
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
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('sub:' || {studentId} || ':' || {id}));", ct);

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
        bool allPassed = true;

        try
        {
            foreach (var tc in testCases)
            {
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
                catch (ServiceUnavailableException ex) when (ex.ErrorCode == "RUNNER_TIMEOUT")
                {
                    finalStatus = SubmissionStatus.ExecutionError;
                    allPassed = false;
                    break;
                }
                catch (ServiceUnavailableException)
                {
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
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('sub:' || {studentId} || ':' || {id}));", ct);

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
                // Infrastructure failure: Refund student quota
                sub.Status = finalStatus;
                sub.AttemptNumber = null;
                sub.LeaseToken = null;
                sub.LeaseUntil = null;
                sub.LeaseHeartbeatAt = null;
                sub.IsCorrect = false;

                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                remainingAttempts = Math.Max(0, Exercise.MaxAttempts - priorConsumed);
                return new SubmissionResultDto(
                    SubmissionId: sub.Id,
                    AttemptNumber: null,
                    Status: finalStatus.ToString(),
                    IsCorrect: false,
                    PointsAwarded: 0,
                    SubmissionsRemaining: remainingAttempts,
                    TestCaseResults: testCaseResults,
                    ExerciseStatus: Exercise.DeriveState(priorConsumed, priorHasCorrect).ToString()
                );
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
            assignedAttempt = priorConsumed + 1;
            sub.AttemptNumber = assignedAttempt;
            sub.Status = finalStatus;
            sub.IsCorrect = (finalStatus == SubmissionStatus.Completed && allPassed);
            sub.LeaseToken = null;
            sub.LeaseUntil = null;
            sub.LeaseHeartbeatAt = null;
            exerciseState = Exercise.DeriveState(assignedAttempt.Value, priorHasCorrect || sub.IsCorrect);

            if (sub.IsCorrect)
            {
                await _db.SaveChangesAsync(ct);

                var rowsInserted = await _db.Database.ExecuteSqlInterpolatedAsync($@"
                    INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
                    VALUES ({Guid.NewGuid()}, {studentId}, 20, {"exercise:" + id}, {DateTime.UtcNow})
                    ON CONFLICT (student_id, reason) DO NOTHING;", ct);

                if (rowsInserted > 0)
                {
                    pointsAwarded = 20;
                    var profile = await _db.StudentProfiles.FirstOrDefaultAsync(sp => sp.StudentId == studentId, ct);
                    if (profile != null)
                    {
                        profile.TotalPoints += 20;
                    }

                    await MilestoneBadgeService.AwardMilestoneBadgesAsync(_db, studentId, DateTime.UtcNow, ct);
                }

                // Check lesson completion gating (Q1 option A: every exercise must be solved)
                var exercise = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == id, ct);
                if (exercise != null)
                {
                    var totalExercises = await _db.Exercises.CountAsync(e => e.LessonId == exercise.LessonId && !e.IsDeleted, ct);
                    var solvedCount = await _db.ExerciseSubmissions
                        .Where(s => s.StudentId == studentId && s.Exercise.LessonId == exercise.LessonId && !s.Exercise.IsDeleted && s.IsCorrect)
                        .Select(s => s.ExerciseId)
                        .Distinct()
                        .CountAsync(ct);

                    var progress = await _db.Progresses.FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == exercise.LessonId, ct);

                    if (solvedCount >= totalExercises)
                    {
                        if (progress != null)
                        {
                            progress.Status = ProgressStatus.Completed;
                            progress.CompletionPercentage = 100.0m;
                            progress.LastAccessedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            _db.Progresses.Add(new Progress
                            {
                                Id = Guid.NewGuid(),
                                StudentId = studentId,
                                LessonId = exercise.LessonId,
                                Status = ProgressStatus.Completed,
                                CompletionPercentage = 100.0m,
                                LastAccessedAt = DateTime.UtcNow,
                                CreatedAt = DateTime.UtcNow
                            });
                        }

                        // Q1 (A1): lesson bonus is identical to the no-exercise completion path.
                        await _db.SaveChangesAsync(ct);
                        await LessonCompletionService.AwardLessonBonusAsync(
                            _db, studentId, exercise.LessonId, DateTime.UtcNow, ct);
                    }
                    else
                    {
                        var percentage = Math.Round(solvedCount * 100.0m / totalExercises, 1);

                        if (progress != null)
                        {
                            progress.Status = progress.Status == ProgressStatus.NotStarted
                                ? ProgressStatus.InProgress
                                : progress.Status;
                            progress.CompletionPercentage = percentage;
                            progress.LastAccessedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            _db.Progresses.Add(new Progress
                            {
                                Id = Guid.NewGuid(),
                                StudentId = studentId,
                                LessonId = exercise.LessonId,
                                Status = ProgressStatus.InProgress,
                                CompletionPercentage = percentage,
                                LastAccessedAt = DateTime.UtcNow,
                                CreatedAt = DateTime.UtcNow
                            });
                        }
                    }
                }
            }

            if (finalStatus == SubmissionStatus.Completed)
            {
                sub.AiFeedback = "PENDING";
                _aiFeedbackQueue.Enqueue(submissionId);
            }

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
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
