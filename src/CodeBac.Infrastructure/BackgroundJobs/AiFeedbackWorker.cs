using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.BackgroundJobs;

public class AiFeedbackWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAiFeedbackQueue _queue;
    private readonly ILogger<AiFeedbackWorker> _logger;

    public AiFeedbackWorker(IServiceScopeFactory scopeFactory, IAiFeedbackQueue queue, ILogger<AiFeedbackWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _queue = queue;
        _logger = logger;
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
            await foreach (var submissionId in _queue.ReadAllAsync(ct))
            {
                await ProcessPendingJobAsync(ct);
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
                await ProcessPendingJobAsync(ct);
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

    private async Task ProcessPendingJobAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var aiService = scope.ServiceProvider.GetRequiredService<IAiService>();

        var workerToken = Guid.NewGuid();

        // 1. Claim next pending or expired job using PostgreSQL SKIP LOCKED
        var pendingSubmissions = await db.ExerciseSubmissions
            .FromSqlInterpolated($@"
                WITH cte AS (
                    SELECT submission_id FROM ""EXERCISE_SUBMISSIONS""
                    WHERE (ai_feedback = 'PENDING' OR (ai_feedback = 'PROCESSING' AND ai_lease_until < NOW()))
                      AND status = 'Completed' AND ai_retry_count < 3
                    ORDER BY submitted_at ASC LIMIT 1 FOR UPDATE SKIP LOCKED
                )
                UPDATE ""EXERCISE_SUBMISSIONS"" s
                SET ai_feedback = 'PROCESSING',
                    ai_lease_token = {workerToken},
                    ai_lease_until = NOW() + INTERVAL '30 seconds',
                    ai_retry_count = s.ai_retry_count + 1
                FROM cte WHERE s.submission_id = cte.submission_id
                RETURNING s.*;")
            .Include(s => s.Exercise)
            .ToListAsync(ct);

        var submission = pendingSubmissions.FirstOrDefault();
        if (submission == null) return;

        try
        {
            var exerciseDesc = submission.Exercise?.Description ?? "Python coding exercise";
            var feedback = await aiService.GetCodeFeedbackAsync(submission.SubmittedCode, exerciseDesc, ct);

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
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate AI feedback for submission {SubmissionId}.", submission.Id);

            if (submission.AiRetryCount >= 3)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($@"
                    UPDATE ""EXERCISE_SUBMISSIONS""
                    SET ai_feedback = 'FEEDBACK_UNAVAILABLE',
                        ai_lease_token = NULL,
                        ai_lease_until = NULL
                    WHERE submission_id = {submission.Id} AND ai_lease_token = {workerToken};", ct);
            }
        }
    }
}

