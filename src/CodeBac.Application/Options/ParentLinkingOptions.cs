using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.Options;

public class ParentLinkingOptions
{
    public const string SectionName = "ParentLinking";

    [Range(1, 100)]
    public int PermitLimit { get; set; } = 5;

    [Range(1, 1440)]
    public int WindowMinutes { get; set; } = 15;
}

