using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.BackgroundJobs;

public class SubmissionOrphanRecoveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SubmissionOrphanRecoveryWorker> _logger;

    public SubmissionOrphanRecoveryWorker(IServiceScopeFactory scopeFactory, ILogger<SubmissionOrphanRecoveryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("SubmissionOrphanRecoveryWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

                // Sweep expired pending leases using PostgreSQL SKIP LOCKED
                var recoveredCount = await db.Database.ExecuteSqlRawAsync(@"
                    WITH cte AS (
                        SELECT submission_id FROM ""EXERCISE_SUBMISSIONS""
                        WHERE status = 'Pending' AND lease_until < NOW()
                        FOR UPDATE SKIP LOCKED
                    )
                    UPDATE ""EXERCISE_SUBMISSIONS"" s
                    SET status = 'ExecutionError',
                        attempt_number = NULL,
                        lease_token = NULL,
                        lease_until = NULL
                    FROM cte
                    WHERE s.submission_id = cte.submission_id;", stoppingToken);

                if (recoveredCount > 0)
                {
                    _logger.LogWarning("Recovered {Count} orphaned submission(s) with expired leases (refunded student attempt quota).", recoveredCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred during orphan submission recovery sweep.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("SubmissionOrphanRecoveryWorker stopped.");
    }
}

