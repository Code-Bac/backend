using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace CodeBac.Infrastructure.Services;

public class CodeRunnerClient : ICodeRunner
{
    private const int MaxLoggedErrorChars = 512;
    private const int MaxLocalOutputChars = 64 * 1024;

    private readonly HttpClient _http;
    private readonly IOptionsMonitor<RunnerOptions> _options;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<CodeRunnerClient> _logger;

    public CodeRunnerClient(
        HttpClient http,
        IOptionsMonitor<RunnerOptions> options,
        IHostEnvironment environment,
        ILogger<CodeRunnerClient> logger)
    {
        _http = http;
        _options = options;
        _environment = environment;
        _logger = logger;
    }

    public async Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        var runnerUrl = opts.BaseUrl;
        var forceLocal = opts.UseLocalSandbox;

        var clampedRequest = request with
        {
            TimeoutSeconds = Math.Clamp(request.TimeoutSeconds, 1, 5)
        };

        if (string.IsNullOrWhiteSpace(runnerUrl) || forceLocal)
        {
            EnsureLocalExecutionAllowed();
            return await ExecuteLocallyAsync(clampedRequest, ct);
        }

        try
        {
            using var response = await _http.PostAsJsonAsync("/run", clampedRequest, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await ReadBoundedErrorAsync(response.Content, ct);
                _logger.LogWarning("Code runner returned {StatusCode}: {ErrorBody}", response.StatusCode, errorBody);
                var message = response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "Execution engine is at capacity; please retry shortly."
                    : "Execution engine failed.";
                throw new ServiceUnavailableException(message, ErrorCodes.RunnerUnavailable);
            }

            var result = await response.Content.ReadFromJsonAsync<RunResult>(cancellationToken: ct);
            return result ?? new RunResult(false, "ExecutionError", -1, string.Empty, "Failed to deserialize runner response.", 0);
        }
        catch (BrokenCircuitException ex)
        {
            _logger.LogWarning(ex, "Code runner circuit breaker is open; failing fast.");
            throw new ServiceUnavailableException("Execution engine temporarily unavailable.", ErrorCodes.RunnerUnavailable);
        }
        catch (TimeoutRejectedException ex)
        {
            _logger.LogError(ex, "Code runner HTTP transport timed out past configured deadline.");
            throw new ServiceUnavailableException("Execution timed out (transport limit).", ErrorCodes.RunnerTimeout);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogError("Code runner HTTP transport timed out past configured deadline.");
            throw new ServiceUnavailableException("Execution timed out (transport limit).", ErrorCodes.RunnerTimeout);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Remote code runner unreachable.");
            // SECURITY: the local path runs student code directly on the API host with no
            // sandbox — it must never be reachable outside Development, even if opted into.
            if (_environment.IsDevelopment() && opts.EnableLocalFallback)
            {
                _logger.LogInformation("Falling back to local execution engine.");
                return await ExecuteLocallyAsync(clampedRequest, ct);
            }

            throw new ServiceUnavailableException("Execution engine unavailable.", ErrorCodes.RunnerUnavailable);
        }
    }

    private static async Task<string> ReadBoundedErrorAsync(HttpContent content, CancellationToken ct)
    {
        try
        {
            await using var stream = await content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: false);
            var buffer = new char[MaxLoggedErrorChars];
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            return read <= 0 ? string.Empty : new string(buffer, 0, read);
        }
        catch
        {
            return string.Empty;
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

    private async Task<RunResult> ExecuteLocallyAsync(RunRequest request, CancellationToken ct)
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
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            process.StartInfo.ArgumentList.Add("-I");
            process.StartInfo.ArgumentList.Add(tempFile);

            // Strip inherited backend secrets (DB connection strings, JWT keys, API keys) from dev child env.
            var safeEnvVars = new[] { "PATH", "Path", "SYSTEMROOT", "SystemRoot", "WINDIR", "TEMP", "TMP" };
            var preserved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in safeEnvVars)
            {
                if (process.StartInfo.Environment.TryGetValue(name, out var val) && !string.IsNullOrEmpty(val))
                {
                    preserved[name] = val;
                }
            }
            process.StartInfo.Environment.Clear();
            foreach (var (k, v) in preserved)
            {
                process.StartInfo.Environment[k] = v;
            }
            process.StartInfo.Environment["PYTHONDONTWRITEBYTECODE"] = "1";

            process.Start();

            // Drain stdout and stderr concurrently with a strict 64 KB cap before waiting for exit
            // to prevent OS pipe-buffer deadlocks and parent OOM.
            var stdoutTask = ReadStreamBoundedAsync(process.StandardOutput, MaxLocalOutputChars, ct);
            var stderrTask = ReadStreamBoundedAsync(process.StandardError, MaxLocalOutputChars, ct);

            if (!string.IsNullOrEmpty(request.Stdin))
            {
                await process.StandardInput.WriteAsync(request.Stdin);
                await process.StandardInput.FlushAsync(ct);
            }
            process.StandardInput.Close();

            var timeoutSeconds = Math.Clamp(request.TimeoutSeconds, 1, 5);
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

            var stdout = (await stdoutTask).Replace("\r\n", "\n");
            var stderr = (await stderrTask).Replace("\r\n", "\n").Replace(tempFile, "solution.py");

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
            _logger.LogError(ex, "Local code execution failed.");
            return new RunResult(
                Success: false,
                ExecutionStatus: "ExecutionError",
                ExitCode: -1,
                Stdout: string.Empty,
                Stderr: "Local code execution failed.",
                ExecutionTimeMs: stopwatch.ElapsedMilliseconds,
                ErrorDetails: "Local code execution failed."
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

    private static async Task<string> ReadStreamBoundedAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder(Math.Min(maxChars, 4096));
        var buf = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buf.AsMemory(0, buf.Length), ct);
                if (read <= 0)
                {
                    break;
                }

                var remaining = maxChars - sb.Length;
                if (remaining > 0)
                {
                    sb.Append(buf, 0, Math.Min(read, remaining));
                }
            }
        }
        catch
        {
            // Process killed or stream closed.
        }

        return sb.ToString();
    }
}
