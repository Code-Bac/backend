namespace CodeBac.Application.Options;

public class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    public int RetentionHours { get; set; } = 24;
    public int CleanupIntervalMinutes { get; set; } = 60;
    public int MaxKeyLength { get; set; } = 128;
}

