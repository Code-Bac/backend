using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Interfaces;
using FluentAssertions;
using Xunit;

namespace CodeBac.IntegrationTests;

public class CodeExecutionIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CodeExecutionIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetSupportedLanguages_ReturnsSuccess_WithPython()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/code/languages");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var languages = await response.Content.ReadFromJsonAsync<List<string>>();
        languages.Should().NotBeNull();
        languages.Should().Contain("python");
    }

    [Fact]
    public async Task RunCode_WhenValidPython_ReturnsSuccessWithStdout()
    {
        var client = _factory.CreateAuthenticatedClient();

        var request = new RunRequest(
            Language: "python",
            Code: "print('Hello, CodeBac!')",
            Stdin: null,
            TimeoutSeconds: 5
        );

        var response = await client.PostAsJsonAsync("/api/v1/code/run", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<RunResult>();
        result.Should().NotBeNull();
        result!.Success.Should().BeTrue();
        result.ExecutionStatus.Should().Be("Success");
        result.ExitCode.Should().Be(0);
        result.Stdout.Trim().Should().Be("Hello, CodeBac!");
    }

    [Fact]
    public async Task RunCode_WhenWithStdin_ProcessesInputCorrectly()
    {
        var client = _factory.CreateAuthenticatedClient();

        var request = new RunRequest(
            Language: "python",
            Code: "x = int(input())\nprint(x * 2)",
            Stdin: "21\n",
            TimeoutSeconds: 5
        );

        var response = await client.PostAsJsonAsync("/api/v1/code/run", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<RunResult>();
        result.Should().NotBeNull();
        result!.Success.Should().BeTrue();
        result.Stdout.Trim().Should().Be("42");
    }

    [Fact]
    public async Task RunCode_WhenRuntimeError_ReturnsRuntimeErrorWithStderr()
    {
        var client = _factory.CreateAuthenticatedClient();

        var request = new RunRequest(
            Language: "python",
            Code: "print(10 / 0)",
            Stdin: null,
            TimeoutSeconds: 5
        );

        var response = await client.PostAsJsonAsync("/api/v1/code/run", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<RunResult>();
        result.Should().NotBeNull();
        result!.Success.Should().BeFalse();
        result.ExecutionStatus.Should().Be("RuntimeError");
        result.ExitCode.Should().NotBe(0);
        result.Stderr.Should().Contain("ZeroDivisionError");
    }

    [Fact]
    public async Task RunCode_WhenInfiniteLoop_ReturnsTimeLimitExceeded_ExitCode124()
    {
        var client = _factory.CreateAuthenticatedClient();

        var request = new RunRequest(
            Language: "python",
            Code: "while True: pass",
            Stdin: null,
            TimeoutSeconds: 2 // Use 2 seconds for faster test completion
        );

        var response = await client.PostAsJsonAsync("/api/v1/code/run", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<RunResult>();
        result.Should().NotBeNull();
        result!.Success.Should().BeFalse();
        result.ExecutionStatus.Should().Be("TimeLimitExceeded");
        result.ExitCode.Should().Be(124);
        result.Stderr.Should().Contain("TimeLimitExceeded");
    }

    [Fact]
    public async Task RunCode_WhenEmptyCode_ReturnsBadRequest()
    {
        var client = _factory.CreateAuthenticatedClient();

        var request = new RunRequest(
            Language: "python",
            Code: "   ",
            Stdin: null,
            TimeoutSeconds: 5
        );

        var response = await client.PostAsJsonAsync("/api/v1/code/run", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RunCode_WhenUnsupportedLanguage_ReturnsBadRequest()
    {
        var client = _factory.CreateAuthenticatedClient();

        var request = new RunRequest(
            Language: "javascript",
            Code: "console.log('hi');",
            Stdin: null,
            TimeoutSeconds: 5
        );

        var response = await client.PostAsJsonAsync("/api/v1/code/run", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

