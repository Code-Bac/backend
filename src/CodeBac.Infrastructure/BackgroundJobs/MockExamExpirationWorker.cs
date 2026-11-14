using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.BackgroundJobs;

/// <summary>
/// Auto-seals expired mock exam attempts (Task BE-15): every 2 minutes, attempts whose
/// deadline (started_at + duration + 1 min grace) has passed while still open are closed
/// with score 0 so the timer cannot be bypassed by never submitting. Unanswered questions
/// remain graded incorrect (is_correct = false), consistent with the sealed score.
/// </summary>
public class MockExamExpirationWorker : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MockExamExpirationWorker> _logger;

    public MockExamExpirationWorker(IServiceScopeFactory scopeFactory, ILogger<MockExamExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("MockExamExpirationWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

                var sealedCount = await db.Database.ExecuteSqlInterpolatedAsync($@"
                    UPDATE ""MOCK_EXAM_ATTEMPTS"" a
                    SET submitted_at = NOW(), score = 0
                    FROM ""MOCK_EXAMS"" e
                    WHERE a.exam_id = e.exam_id
                      AND a.submitted_at IS NULL
                      AND a.started_at + make_interval(mins => e.duration_minutes) + {Grace} < NOW();", stoppingToken);

                if (sealedCount > 0)
                {
                    _logger.LogWarning(
                        "Auto-sealed {Count} expired mock exam attempt(s) with score 0.",
                        sealedCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred during mock exam expiration sweep.");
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

        _logger.LogInformation("MockExamExpirationWorker stopped.");
    }
}
