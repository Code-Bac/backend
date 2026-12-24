using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.Options;

public class RunnerOptions
{
    public const string SectionName = "Runner";

    public string? BaseUrl { get; set; }
    public string? InternalKey { get; set; }
    public bool UseLocalSandbox { get; set; }
    public bool EnableLocalFallback { get; set; }
    public List<string> SupportedLanguages { get; set; } = [];

    [Range(1, 60)]
    public int TimeoutSeconds { get; set; } = 8;

    [Range(0, 3)]
    public int MaxRetryAttempts { get; set; } = 1;

    [Range(10, 5000)]
    public int RetryDelayMs { get; set; } = 200;

    [Range(2, 50)]
    public int CircuitBreakerMinimumThroughput { get; set; } = 5;

    [Range(1, 300)]
    public int CircuitBreakerBreakDurationSeconds { get; set; } = 30;

    public IReadOnlyList<string> GetNormalizedLanguages() =>
        SupportedLanguages
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

