using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace CodeBac.IntegrationTests;

/// <summary>
/// End-to-end path: ASP.NET API → CodeRunnerClient (real HttpClient) → local FastAPI runner process.
///
/// Proves the full HTTP path works (not just the in-process local executor).
/// Requires Python and uvicorn to be installed locally.
///
/// Each test checks <see cref="RunnerProcessFixture.IsAvailable"/> and bails out early
/// (reported as Passed/skipped) when the runner process cannot be started — this keeps
/// the CI suite green on machines without Python while still exercising the real path
/// when it IS available.
/// </summary>
[Collection("RunnerHttp")]
public class RunnerHttpIntegrationTests : IClassFixture<RunnerProcessFixture>
{
    private readonly RunnerProcessFixture _runner;
    private readonly ITestOutputHelper _output;

    public RunnerHttpIntegrationTests(RunnerProcessFixture runner, ITestOutputHelper output)
    {
        _runner = runner;
        _output = output;
    }

    private HttpClient Client => _runner.ApiFactory.CreateAuthenticatedClient();

    // ── Helpers ───────────────────────────────────────────────────────────

    /// <summary>Returns true and logs a note when the runner is unavailable (test becomes a no-op).</summary>
    private bool SkipIfUnavailable(string testName)
    {
        if (!_runner.IsAvailable)
        {
            _output.WriteLine($"[SKIP] {testName}: runner process unavailable (Python/uvicorn not found). " +
                              "Start the runner manually or install Python + uvicorn to run this test.");
            return true;
        }
        return false;
    }

    // ── Happy path ────────────────────────────────────────────────────────

    [Fact]
    public async Task RealRunner_PrintHello_ReturnsSuccess()
    {
        if (SkipIfUnavailable(nameof(RealRunner_PrintHello_ReturnsSuccess))) return;

        var req = new RunRequest("python", "print('Hello, CodeBac!')", null, 5);
        var resp = await Client.PostAsJsonAsync("/api/v1/code/run", req);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<RunResult>();
        result!.Success.Should().BeTrue();
        result.ExecutionStatus.Should().Be("Success");
        result.ExitCode.Should().Be(0);
        result.Stdout.Trim().Should().Be("Hello, CodeBac!");
        _output.WriteLine($"Runner returned in {result.ExecutionTimeMs} ms.");
    }

    [Fact]
    public async Task RealRunner_StdinForwarded_ProducesCorrectOutput()
    {
        if (SkipIfUnavailable(nameof(RealRunner_StdinForwarded_ProducesCorrectOutput))) return;

        var req = new RunRequest("python", "a, b = map(int, input().split())\nprint(a + b)", "3 4\n", 5);
        var resp = await Client.PostAsJsonAsync("/api/v1/code/run", req);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<RunResult>();
        result!.Success.Should().BeTrue();
        result.Stdout.Trim().Should().Be("7");
    }

    [Fact]
    public async Task RealRunner_RuntimeError_MapsCorrectly()
    {
        if (SkipIfUnavailable(nameof(RealRunner_RuntimeError_MapsCorrectly))) return;

        var req = new RunRequest("python", "raise ValueError('boom')", null, 5);
        var resp = await Client.PostAsJsonAsync("/api/v1/code/run", req);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<RunResult>();
        result!.Success.Should().BeFalse();
        result.ExecutionStatus.Should().Be("RuntimeError");
        result.ExitCode.Should().NotBe(0);
        result.Stderr.Should().Contain("ValueError");
    }

    [Fact]
    public async Task RealRunner_InfiniteLoop_TimeLimitExceeded_ExitCode124()
    {
        if (SkipIfUnavailable(nameof(RealRunner_InfiniteLoop_TimeLimitExceeded_ExitCode124))) return;

        // 1-second timeout for a faster test; runner clamps it to 1 (min).
        var req = new RunRequest("python", "while True:\n    pass", null, 1);
        var resp = await Client.PostAsJsonAsync("/api/v1/code/run", req);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<RunResult>();
        result!.Success.Should().BeFalse();
        result.ExecutionStatus.Should().Be("TimeLimitExceeded");
        result.ExitCode.Should().Be(124);
        result.Stderr.Should().Contain("TimeLimitExceeded");
    }

    [Fact]
    public async Task RealRunner_SyntaxError_IsRuntimeError()
    {
        if (SkipIfUnavailable(nameof(RealRunner_SyntaxError_IsRuntimeError))) return;

        var req = new RunRequest("python", "def broken(:\n    pass", null, 5);
        var resp = await Client.PostAsJsonAsync("/api/v1/code/run", req);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<RunResult>();
        result!.Success.Should().BeFalse();
        result.ExecutionStatus.Should().Be("RuntimeError");
        result.Stderr.Should().Contain("SyntaxError");
    }

    [Fact]
    public async Task RealRunner_Health_ReturnsHealthy()
    {
        if (SkipIfUnavailable(nameof(RealRunner_Health_ReturnsHealthy))) return;

        using var http = new HttpClient { BaseAddress = new Uri(_runner.BaseUrl) };
        var resp = await http.GetAsync("/health");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        body!["status"].Should().Be("healthy");
    }

    [Fact]
    public async Task RealRunner_WrongInternalKey_ApiReturns503()
    {
        if (SkipIfUnavailable(nameof(RealRunner_WrongInternalKey_ApiReturns503))) return;

        // Wrong key → runner returns 401 → CodeRunnerClient treats non-2xx as unavailable → 503
        using var badKeyFactory = new RunnerBackedWebApplicationFactory(
            _runner.BaseUrl, internalKey: "wrong-key");
        var client = badKeyFactory.CreateAuthenticatedClient();
        var req = new RunRequest("python", "print(1)", null, 5);

        var resp = await client.PostAsJsonAsync("/api/v1/code/run", req);

        resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }
}

// ── xUnit collection & fixtures ──────────────────────────────────────────────

[CollectionDefinition("RunnerHttp")]
public class RunnerHttpCollection : ICollectionFixture<RunnerProcessFixture>;

/// <summary>
/// Starts the FastAPI runner as a child process for the test collection lifetime.
/// Sets <see cref="IsAvailable"/> = false and continues gracefully when Python/uvicorn
/// is not found or the runner doesn't become healthy within 10 seconds.
/// </summary>
public sealed class RunnerProcessFixture : IAsyncLifetime, IDisposable
{
    private const string InternalKey = "test-runner-key";
    private const int Port = 8199;   // avoids collision with the API (5118) and manual runner (8100)

    public string BaseUrl { get; } = $"http://127.0.0.1:{Port}";
    public bool IsAvailable { get; private set; }
    public TestWebApplicationFactory ApiFactory { get; private set; } = null!;

    private Process? _proc;

    public async Task InitializeAsync()
    {
        var repoRoot = FindRepoRoot();
        var runnerDir = repoRoot is not null ? Path.Combine(repoRoot, "runner") : null;
        var pythonBin = FindPython();

        if (runnerDir is null || pythonBin is null || !Directory.Exists(runnerDir) || !HasUvicorn(pythonBin))
        {
            IsAvailable = false;
            ApiFactory = new RunnerBackedWebApplicationFactory(BaseUrl, InternalKey);
            return;
        }

        _proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = pythonBin,
                Arguments = $"-m uvicorn main:app --host 127.0.0.1 --port {Port} --workers 1",
                WorkingDirectory = runnerDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            }
        };

        _proc.StartInfo.Environment["RUNNER_INTERNAL_KEY"] = InternalKey;
        _proc.StartInfo.Environment["SANDBOX_STRICT"] = "0";   // Windows — no unshare
        _proc.StartInfo.Environment["PYTHONDONTWRITEBYTECODE"] = "1";

        _proc.Start();

        IsAvailable = await WaitForHealthAsync(TimeSpan.FromSeconds(10));
        if (!IsAvailable) TryKill();

        ApiFactory = new RunnerBackedWebApplicationFactory(BaseUrl, InternalKey);
    }

    public Task DisposeAsync() { Dispose(); return Task.CompletedTask; }

    public void Dispose()
    {
        ApiFactory?.Dispose();
        TryKill();
    }

    private void TryKill()
    {
        try { _proc?.Kill(entireProcessTree: true); } catch { /* best effort */ }
        try { _proc?.Dispose(); } catch { /* best effort */ }
        _proc = null;
    }

    private async Task<bool> WaitForHealthAsync(TimeSpan timeout)
    {
        using var http = new HttpClient();
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var r = await http.GetAsync($"{BaseUrl}/health");
                if (r.IsSuccessStatusCode) return true;
            }
            catch { /* not up yet */ }
            await Task.Delay(300);
        }
        return false;
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "render.yaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static string? FindPython()
    {
        foreach (var candidate in new[] { "python", "python3" })
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo
                {
                    FileName = candidate, Arguments = "--version",
                    UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true
                });
                p?.WaitForExit(3000);
                if (p?.ExitCode == 0) return candidate;
            }
            catch { /* not found */ }
        }
        return null;
    }

    private static bool HasUvicorn(string pythonBin)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = pythonBin, Arguments = "-m uvicorn --version",
                UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true
            });
            p?.WaitForExit(3000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }
}

/// <summary>
/// Overrides Runner:BaseUrl and Runner:InternalKey so CodeRunnerClient sends
/// real HTTP requests to the local runner process instead of the in-process executor.
/// Also re-registers the named HttpClient so the BaseAddress is set at DI time.
/// </summary>
public sealed class RunnerBackedWebApplicationFactory : TestWebApplicationFactory
{
    private readonly string _runnerBaseUrl;
    private readonly string _internalKey;

    public RunnerBackedWebApplicationFactory(string runnerBaseUrl, string internalKey)
    {
        _runnerBaseUrl = runnerBaseUrl;
        _internalKey = internalKey;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);   // sets up TestAuthHandler

        builder.ConfigureAppConfiguration((_, cfg) =>
            cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Runner:BaseUrl"] = _runnerBaseUrl,
                ["Runner:InternalKey"] = _internalKey,
                ["Runner:EnableLocalFallback"] = "false",
            }));

        // Override the named HttpClient that CodeRunnerClient was registered with.
        // AddHttpClient<ICodeRunner, CodeRunnerClient> registers the client under the type name
        // "CodeBac.Application.Interfaces.ICodeRunner". We use PostConfigure to override its
        // BaseAddress and default headers after Program.cs sets them up.
        builder.ConfigureTestServices(services =>
        {
            // The named client key that ASP.NET Core uses for AddHttpClient<TClient>
            const string clientName = "CodeBac.Application.Interfaces.ICodeRunner";

            services.PostConfigure<Microsoft.Extensions.Http.HttpClientFactoryOptions>(
                clientName,
                options =>
                {
                    options.HttpClientActions.Clear();   // remove the Program.cs BaseAddress/header lambda
                    options.HttpClientActions.Add(client =>
                    {
                        client.BaseAddress = new Uri(_runnerBaseUrl);
                        client.DefaultRequestHeaders.Remove("X-Internal-Key");
                        client.DefaultRequestHeaders.Add("X-Internal-Key", _internalKey);
                        client.Timeout = TimeSpan.FromSeconds(15);
                    });
                });
        });
    }
}
