using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.Options;

public class AiServiceOptions
{
    public const string SectionName = "AiService";

    public string? BaseUrl { get; set; }

    /// <summary>
    /// Shared secret sent via the <c>X-Internal-Key</c> header. Supplied only from configuration
    /// or secrets and never logged.
    /// </summary>
    public string? InternalKey { get; set; }

    [Range(1, 300)]
    public int TimeoutSeconds { get; set; } = 80;

    /// <summary>
    /// Optional timeout override for question generation calls (Colab/GPU can take 10–30s per question).
    /// Falls back to <see cref="TimeoutSeconds"/> when unset.
    /// </summary>
    [Range(1, 300)]
    public int? QuestionGenerationTimeoutSeconds { get; set; }

    public int EffectiveQuestionGenerationTimeoutSeconds =>
        QuestionGenerationTimeoutSeconds ?? Math.Max(150, TimeoutSeconds);

    [Range(0, 3)]
    public int MaxRetryAttempts { get; set; } = 0;

    [Range(10, 5000)]
    public int RetryDelayMs { get; set; } = 200;

    [Range(2, 50)]
    public int CircuitBreakerMinimumThroughput { get; set; } = 5;

    [Range(1, 300)]
    public int CircuitBreakerBreakDurationSeconds { get; set; } = 30;
}

