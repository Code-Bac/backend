using System.Diagnostics;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Services;

public class CodeRunnerClient : ICodeRunner
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<CodeRunnerClient> _logger;

    public CodeRunnerClient(
        HttpClient http,
        IConfiguration config,
        IHostEnvironment environment,
        ILogger<CodeRunnerClient> logger)
    {
        _http = http;
        _config = config;
        _environment = environment;
        _logger = logger;
    }

    public async Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default)
    {
        var runnerUrl = _config["Runner:BaseUrl"];
        var forceLocal = _config.GetValue<bool>("Runner:UseLocalSandbox", false);

        if (string.IsNullOrWhiteSpace(runnerUrl) || forceLocal)
        {
            EnsureLocalExecutionAllowed();
            return await ExecuteLocallyAsync(request, ct);
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8)); // 8.0s HTTP transport deadline (ADR-007)

            var response = await _http.PostAsJsonAsync("/run", request, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Code runner returned {StatusCode}: {ErrorBody}", response.StatusCode, errorBody);
                throw new ServiceUnavailableException("Execution engine failed.", "RUNNER_UNAVAILABLE");
            }

            var result = await response.Content.ReadFromJsonAsync<RunResult>(cancellationToken: ct);
            return result ?? new RunResult(false, "ExecutionError", -1, string.Empty, "Failed to deserialize runner response.", 0);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogError("Code runner HTTP transport timed out past 8.0s deadline.");
            throw new ServiceUnavailableException("Execution timed out (transport limit).", "RUNNER_TIMEOUT");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Remote code runner unreachable.");
            // SECURITY: the local path runs student code directly on the API host with no
            // sandbox — it must never be reachable outside Development, even if opted into.
            if (_environment.IsDevelopment() && _config.GetValue<bool>("Runner:EnableLocalFallback", false))
            {
                _logger.LogInformation("Falling back to local execution engine.");
                return await ExecuteLocallyAsync(request, ct);
            }

            throw new ServiceUnavailableException("Execution engine unavailable.", "RUNNER_UNAVAILABLE");
        }
    }

    /// <summary>
    /// Guards the un-sandboxed local execution path: student-supplied code runs as a host
    /// process, so outside Development it is a remote-code-execution vector and is refused.
    /// </summary>
    private void EnsureLocalExecutionAllowed()
    {
        if (_environment.IsDevelopment())
        {
            return;
        }

        _logger.LogError(
            "Local (in-process) code execution was requested outside Development; refusing. Configure Runner:BaseUrl to a sandboxed runner.");
        throw new ServiceUnavailableException(
            "The remote execution engine is not configured. Local execution is disabled outside Development.",
            "RUNNER_UNAVAILABLE");
    }

    private static async Task<RunResult> ExecuteLocallyAsync(RunRequest request, CancellationToken ct)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"codebac_{Guid.NewGuid():N}.py");
        await File.WriteAllTextAsync(tempFile, request.Code, ct);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "python",
                Arguments = $"\"{tempFile}\"",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            process.Start();

            if (!string.IsNullOrEmpty(request.Stdin))
            {
                await process.StandardInput.WriteAsync(request.Stdin);
                await process.StandardInput.FlushAsync(ct);
            }
            process.StandardInput.Close();

            var timeoutSeconds = request.TimeoutSeconds > 0 ? request.TimeoutSeconds : 5;
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), ct);
            var processTask = process.WaitForExitAsync(ct);

            var completed = await Task.WhenAny(processTask, timeoutTask);
            stopwatch.Stop();

            if (completed == timeoutTask)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* Ignore kill race */ }

                return new RunResult(
                    Success: false,
                    ExecutionStatus: "TimeLimitExceeded",
                    ExitCode: 124,
                    Stdout: string.Empty,
                    Stderr: $"TimeLimitExceeded: Execution exceeded {timeoutSeconds}.0 seconds.",
                    ExecutionTimeMs: timeoutSeconds * 1000,
                    ErrorDetails: "Process terminated by time limit."
                );
            }

            var stdout = await process.StandardOutput.ReadToEndAsync(ct);
            var stderr = await process.StandardError.ReadToEndAsync(ct);

            bool isSuccess = process.ExitCode == 0;
            string status = isSuccess ? "Success" : "RuntimeError";

            return new RunResult(
                Success: isSuccess,
                ExecutionStatus: status,
                ExitCode: process.ExitCode,
                Stdout: stdout,
                Stderr: stderr,
                ExecutionTimeMs: stopwatch.ElapsedMilliseconds,
                ErrorDetails: isSuccess ? null : stderr
            );
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new RunResult(
                Success: false,
                ExecutionStatus: "ExecutionError",
                ExitCode: -1,
                Stdout: string.Empty,
                Stderr: ex.Message,
                ExecutionTimeMs: stopwatch.ElapsedMilliseconds,
                ErrorDetails: ex.ToString()
            );
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
            catch { /* Ignore temp cleanup errors */ }
        }
    }
}

