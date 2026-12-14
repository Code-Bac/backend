namespace CodeBac.Application.Options;

public class RunnerOptions
{
    public const string SectionName = "Runner";

    public string? BaseUrl { get; set; }
    public string? InternalKey { get; set; }
    public List<string> SupportedLanguages { get; set; } = [];

    public IReadOnlyList<string> GetNormalizedLanguages() =>
        SupportedLanguages
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

