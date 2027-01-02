using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.Options;

public class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 1000)]
    public int AiStudentPermitLimit { get; set; } = 20;

    [Range(1, 5000)]
    public int AiElevatedPermitLimit { get; set; } = 60;

    [Range(1, 3600)]
    public int AiWindowSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int CodeRunPermitLimit { get; set; } = 10;

    [Range(1, 3600)]
    public int CodeRunWindowSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int CommunityWritePermitLimit { get; set; } = 10;

    [Range(1, 3600)]
    public int CommunityWriteWindowSeconds { get; set; } = 300;

    [Range(1, 1000)]
    public int AuthIpPermitLimit { get; set; } = 10;

    [Range(1, 3600)]
    public int AuthIpWindowSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int AuthResendPermitLimit { get; set; } = 5;

    [Range(1, 3600)]
    public int AuthResendWindowSeconds { get; set; } = 600;

    [Range(1, 10000)]
    public int GlobalPermitLimit { get; set; } = 300;

    [Range(1, 3600)]
    public int GlobalWindowSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int AuthRegisterPermitLimit { get; set; } = 10;

    [Range(1, 3600)]
    public int AuthRegisterWindowSeconds { get; set; } = 600;

    [Range(1, 1000)]
    public int AuthSessionPermitLimit { get; set; } = 30;

    [Range(1, 3600)]
    public int AuthSessionWindowSeconds { get; set; } = 60;

    [Range(1, 1000)]
    public int ReadHeavyPermitLimit { get; set; } = 60;

    [Range(1, 3600)]
    public int ReadHeavyWindowSeconds { get; set; } = 60;
}

