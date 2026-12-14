namespace CodeBac.Application.Common;

/// <summary>
/// Ambient correlation ID holder shared across the current async execution flow,
/// allowing outbound HTTP handlers to forward the active correlation ID even outside HttpContext.
/// </summary>
public static class CorrelationContext
{
    public const string HeaderName = "X-Correlation-Id";

    private static readonly AsyncLocal<string?> CurrentId = new();

    public static string? Current
    {
        get => CurrentId.Value;
        set => CurrentId.Value = value;
    }
}

