using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.BackgroundJobs;

public class AiFeedbackWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAiFeedbackQueue _queue;
    private readonly IOptionsMonitor<AiServiceOptions>? _aiOptions;
    private readonly ILogger<AiFeedbackWorker> _logger;

    public AiFeedbackWorker(
        IServiceScopeFactory scopeFactory,
        IAiFeedbackQueue queue,
        ILogger<AiFeedbackWorker> logger,
        IOptionsMonitor<AiServiceOptions>? aiOptions = null)
    {
        _scopeFactory = scopeFactory;
        _queue = queue;
        _logger = logger;
        _aiOptions = aiOptions;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AiFeedbackWorker background processor started.");

        // Spawn queue listener task alongside periodic poll
        var queueTask = ListenToQueueAsync(stoppingToken);
        var sweepTask = PeriodicSweepAsync(stoppingToken);

        await Task.WhenAll(queueTask, sweepTask);
    }

    private async Task ListenToQueueAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var _ in _queue.ReadAllAsync(ct))
            {
                try
                {
                    await ProcessNextJobAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred while processing queued AI feedback job.");
                    try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { break; }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task PeriodicSweepAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await FailExhaustedProcessingJobsAsync(ct);
                await ProcessNextJobAsync(ct);
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in AiFeedbackWorker sweep loop.");
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch { break; }
            }
        }
    }

    private async Task FailExhaustedProcessingJobsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var cleaned = await AiFeedbackClaim.FailExhaustedProcessingAsync(db, ct);
        if (cleaned > 0)
        {
            _logger.LogWarning("Transitioned {Count} exhausted stuck AI feedback jobs to FEEDBACK_UNAVAILABLE.", cleaned);
        }
    }

    /// <summary>
    /// Claims and processes a single pending AI feedback job if one is available.
    /// Returns <c>true</c> if a job was claimed; otherwise <c>false</c>.
    /// </summary>
    public async Task<bool> ProcessNextJobAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var aiService = scope.ServiceProvider.GetRequiredService<IAiService>();

        var workerToken = Guid.NewGuid();
        var aiTimeoutSeconds = Math.Clamp(_aiOptions?.CurrentValue.TimeoutSeconds ?? 80, 30, 300);
        var leaseDuration = TimeSpan.FromSeconds(aiTimeoutSeconds + 30);

        // 1. Claim next pending or lease-expired job using PostgreSQL SKIP LOCKED.
        var submissionId = await AiFeedbackClaim.ClaimNextAsync(
            db, workerToken, leaseDuration, ct);

        if (submissionId is null) return false;

        var submission = await db.ExerciseSubmissions
            .Include(s => s.Exercise)
                .ThenInclude(e => e.TestCases)
            .FirstOrDefaultAsync(s => s.Id == submissionId, ct);

        if (submission == null) return true;

        if (!submission.ShouldRequestAiReview())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE ""EXERCISE_SUBMISSIONS""
                SET ai_feedback = NULL,
                    ai_lease_token = NULL,
                    ai_lease_until = NULL
                WHERE submission_id = {submission.Id} AND ai_lease_token = {workerToken};", ct);
            return true;
        }

        try
        {
            var exerciseDesc = submission.Exercise?.Description ?? "Python coding exercise";
            var executionStatus = submission.IsCorrect ? "Success" : "Failed";
            var testResults = (submission.Exercise?.TestCases ?? [])
                .OrderBy(tc => tc.OrderIndex)
                .Select(tc => new CodeReviewTestResultDto(
                    Input: tc.IsHidden ? null : tc.Input,
                    ExecutionStatus: executionStatus,
                    Passed: submission.IsCorrect,
                    IsHidden: tc.IsHidden))
                .ToList();

            var review = await aiService.ReviewCodeAsync(
                new CodeReviewRequestDto(
                    exerciseDesc,
                    "python",
                    submission.SubmittedCode,
                    testResults,
                    ReplyLanguage: "ar"),
                ct);

            if (!submission.IsCorrect)
            {
                review = SanitizeIncorrectSubmissionReview(review, submission.Exercise?.SolutionCode);
            }

            var trimmedFeedback = review.Feedback?.Trim();
            var feedback = string.IsNullOrWhiteSpace(trimmedFeedback)
                || trimmedFeedback is ExerciseSubmission.AiFeedbackPending
                    or ExerciseSubmission.AiFeedbackProcessing
                    or ExerciseSubmission.AiFeedbackUnavailable
                ? ExerciseSubmission.AiFeedbackUnavailable
                : CodeReviewFeedbackCodec.Serialize(review) ?? ExerciseSubmission.AiFeedbackUnavailable;

            // 2. Commit conditionally (only if worker still owns the lease)
            var rowsAffected = await db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE ""EXERCISE_SUBMISSIONS""
                SET ai_feedback = {feedback},
                    ai_lease_token = NULL,
                    ai_lease_until = NULL
                WHERE submission_id = {submission.Id} AND ai_lease_token = {workerToken};", ct);

            if (rowsAffected == 0)
            {
                _logger.LogWarning("AI lease expired for submission {SubmissionId}; feedback discarded.", submission.Id);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate AI feedback for submission {SubmissionId}.", submission.Id);

            var nextState = submission.AiRetryCount >= ExerciseSubmission.MaxAiRetries
                ? ExerciseSubmission.AiFeedbackUnavailable
                : ExerciseSubmission.AiFeedbackPending;

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE ""EXERCISE_SUBMISSIONS""
                SET ai_feedback = {nextState},
                    ai_lease_token = NULL,
                    ai_lease_until = NULL
                WHERE submission_id = {submission.Id} AND ai_lease_token = {workerToken};", ct);
        }

        return true;
    }

    private static CodeReviewResponseDto SanitizeIncorrectSubmissionReview(
        CodeReviewResponseDto review,
        string? solutionCode)
    {
        var protectedSolutions = string.IsNullOrWhiteSpace(solutionCode)
            ? Array.Empty<string>()
            : [solutionCode];

        var safeFeedback = !string.IsNullOrWhiteSpace(review.Feedback) &&
                           SolutionLeakGuard.ContainsBlockedSolution(review.Feedback, protectedSolutions)
            ? "راجع منطق الحل خطوة بخطوة وتأكد من مطابقة المخرجات لحالات الاختبار، ثم حاول مرة أخرى."
            : review.Feedback;

        var safeSuggestions = review.Suggestions?
            .Select(s =>
            {
                var safeExample = !string.IsNullOrWhiteSpace(s.Example) &&
                                  SolutionLeakGuard.ContainsBlockedSolution(s.Example, protectedSolutions)
                    ? null
                    : s.Example;
                var safeWhy = !string.IsNullOrWhiteSpace(s.Why) &&
                              SolutionLeakGuard.ContainsBlockedSolution(s.Why, protectedSolutions)
                    ? "تحقق من هذه الخطوة في الكود دون كشف الحل الكامل."
                    : s.Why;
                return s with { Why = safeWhy, Example = safeExample };
            })
            .ToList();

        return review with
        {
            Feedback = safeFeedback,
            Suggestions = safeSuggestions
        };
    }
}
