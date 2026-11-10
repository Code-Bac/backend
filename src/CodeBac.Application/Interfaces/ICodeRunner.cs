using System.Text.Json.Serialization;

namespace CodeBac.Application.Interfaces;

public record RunRequest(
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("stdin")] string? Stdin = null,
    [property: JsonPropertyName("timeoutSeconds")] int TimeoutSeconds = 5
);

public record RunResult(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("executionStatus")] string ExecutionStatus,
    [property: JsonPropertyName("exitCode")] int ExitCode,
    [property: JsonPropertyName("stdout")] string Stdout,
    [property: JsonPropertyName("stderr")] string Stderr,
    [property: JsonPropertyName("executionTimeMs")] long ExecutionTimeMs,
    [property: JsonPropertyName("errorDetails")] string? ErrorDetails = null
);

public interface ICodeRunner
{
    Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default);
}
