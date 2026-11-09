namespace CodeBac.Application.Interfaces;

public record RunRequest(string Language, string Code, string? Stdin = null, int TimeoutSeconds = 10);
public record RunResult(bool Success, string Stdout, string Stderr, int ExitCode, long ExecutionMs);

public interface ICodeRunner
{
    Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default);
}
