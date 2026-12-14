using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.BackgroundJobs;

/// <summary>
/// Periodically purges expired idempotency records according to <see cref="IdempotencyOptions.RetentionHours"/>.
/// </summary>
public class IdempotencyCleanupWorker : BackgroundService
{
    private readonly IIdempotencyService _idempotency;
    private readonly IOptionsMonitor<IdempotencyOptions> _options;
    private readonly ILogger<IdempotencyCleanupWorker> _logger;

    public IdempotencyCleanupWorker(
        IIdempotencyService idempotency,
        IOptionsMonitor<IdempotencyOptions> options,
        ILogger<IdempotencyCleanupWorker> logger)
    {
        _idempotency = idempotency;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("IdempotencyCleanupWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var deleted = await _idempotency.CleanupExpiredAsync(stoppingToken);
                if (deleted > 0)
                {
                    _logger.LogInformation("Purged {Count} expired idempotency record(s).", deleted);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while cleaning up expired idempotency records.");
            }

            var intervalMinutes = Math.Max(1, _options.CurrentValue.CleanupIntervalMinutes);
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("IdempotencyCleanupWorker stopped.");
    }
}

