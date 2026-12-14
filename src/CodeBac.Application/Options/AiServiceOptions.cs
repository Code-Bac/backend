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

    [Range(1, 120)]
    public int TimeoutSeconds { get; set; } = 10;
}

