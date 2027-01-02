using CodeBac.Application.Options;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.BackgroundJobs;

/// <summary>
/// Periodically seals abandoned quiz and mock-exam attempts whose deadline (+ grace period)
/// has passed while still open, closing them with score 0 so timers cannot be bypassed
/// without an incoming request.
/// </summary>
public class AttemptExpirationWorker : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<AssessmentOptions> _options;
    private readonly ILogger<AttemptExpirationWorker> _logger;

    public AttemptExpirationWorker(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<AssessmentOptions> options,
        ILogger<AttemptExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AttemptExpirationWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SealExpiredAttemptsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred during attempt expiration sweep.");
            }

            try
            {
                await Task.Delay(SweepInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("AttemptExpirationWorker stopped.");
    }

    /// <summary>
    /// Atomically and idempotently seals all expired open quiz and mock-exam attempts with score 0.
    /// </summary>
    public async Task<(int QuizzesSealed, int MockExamsSealed)> SealExpiredAttemptsAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var quizOptions = _options.Value.Quiz;
        var quizWindowMinutes = quizOptions.DurationMinutes + quizOptions.GracePeriodMinutes;

        var quizzesSealed = await db.Database.ExecuteSqlInterpolatedAsync($@"
            WITH expired AS (
                SELECT a.attempt_id
                FROM ""QUIZ_ATTEMPTS"" a
                WHERE a.status = 'InProgress'
                  AND a.submitted_at IS NULL
                  AND a.started_at + make_interval(mins => {quizWindowMinutes}) < {now}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE ""QUIZ_ATTEMPTS"" a
            SET status = 'Expired',
                submitted_at = {now},
                score = 0
            FROM expired
            WHERE a.attempt_id = expired.attempt_id;", ct);

        var mockExamsSealed = await db.Database.ExecuteSqlInterpolatedAsync($@"
            WITH expired AS (
                SELECT a.attempt_id
                FROM ""MOCK_EXAM_ATTEMPTS"" a
                INNER JOIN ""MOCK_EXAMS"" e ON a.exam_id = e.exam_id
                WHERE a.submitted_at IS NULL
                  AND a.started_at + make_interval(mins => LEAST(GREATEST(e.duration_minutes, 1), 600) + {MockExamAttempt.GraceMinutes}) < {now}
                FOR UPDATE OF a SKIP LOCKED
            )
            UPDATE ""MOCK_EXAM_ATTEMPTS"" a
            SET submitted_at = {now},
                score = 0
            FROM expired
            WHERE a.attempt_id = expired.attempt_id;", ct);

        if (quizzesSealed > 0 || mockExamsSealed > 0)
        {
            _logger.LogWarning(
                "Auto-sealed {QuizCount} expired quiz attempt(s) and {MockExamCount} expired mock exam attempt(s) with score 0.",
                quizzesSealed,
                mockExamsSealed);
        }

        return (quizzesSealed, mockExamsSealed);
    }
}

