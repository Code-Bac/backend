using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class ResilienceTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ResilienceTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RunnerFailure_Returns503_NoAttemptConsumed()
    {
        var handler = new CountingHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        await using var app = CreateFactoryWithRunnerHandler(handler, maxRetries: 1, retryDelayMs: 20, minThroughput: 10);
        var (studentId, exerciseId) = await SeedStudentAndExerciseAsync(app);
        var client = CreateStudentClient(app, studentId);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exerciseId}/submit",
            new SubmitExerciseRequest("print(5)"));

        submitResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using (var doc = JsonDocument.Parse(await submitResp.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RunnerUnavailable);
        }

        // Initial attempt + 1 bounded retry = 2 calls total
        handler.CallCount.Should().Be(2);

        // No exercise attempt was consumed
        var detailResp = await client.GetAsync($"/api/v1/exercises/{exerciseId}");
        detailResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await detailResp.Content.ReadFromJsonAsync<ExerciseDetailDto>(TestJson.Options);
        detail!.SubmissionsUsed.Should().Be(0);
        detail.SubmissionsRemaining.Should().Be(Exercise.MaxAttempts);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var consumedCount = await db.ExerciseSubmissions
            .AsNoTracking()
            .CountAsync(s => s.StudentId == studentId && s.ExerciseId == exerciseId && s.AttemptNumber != null);
        consumedCount.Should().Be(0);
    }

    [Fact]
    public async Task AiTimeout_FallsBackOr503()
    {
        var slowHandler = new CountingHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await using var app = CreateFactoryWithAiHandler(
            slowHandler, timeoutSeconds: 1, maxRetries: 1, retryDelayMs: 20, minThroughput: 20);
        var (studentId, exerciseId) = await SeedStudentAndExerciseAsync(app, authoredHint: "Authored fallback hint #1");
        var client = CreateStudentClient(app, studentId);

        // 1. Tutor endpoint returns 503 AI_UNAVAILABLE on timeout
        var tutorResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Explain loops",
            language = "en"
        });
        tutorResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using (var doc = JsonDocument.Parse(await tutorResp.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AiUnavailable);
        }

        // 2. Hints endpoint falls back cleanly to the authored hint (200 OK)
        var hintResp = await client.PostAsync($"/api/v1/exercises/{exerciseId}/hints", null);
        hintResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var hintDto = await hintResp.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        hintDto.Should().NotBeNull();
        hintDto!.Content.Should().Be("Authored fallback hint #1");
        hintDto.IsFallback.Should().BeTrue();
    }

    [Fact]
    public async Task CircuitOpens()
    {
        var runnerHandler = new CountingHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        await using var app = CreateFactoryWithRunnerHandler(
            runnerHandler, maxRetries: 0, retryDelayMs: 10, minThroughput: 3, breakDurationSeconds: 30);
        var client = CreateStudentClient(app, Guid.NewGuid());

        // Trigger enough consecutive failures to trip the circuit breaker (MinimumThroughput = 3)
        for (var i = 0; i < 3; i++)
        {
            var r = await client.PostAsJsonAsync("/api/v1/code/run", new RunRequest("python", "print(1)", null, 2));
            r.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        }

        var callsBeforeOpen = runnerHandler.CallCount;
        callsBeforeOpen.Should().Be(3);

        // Next request must short-circuit immediately without hitting the downstream runner handler
        var blocked = await client.PostAsJsonAsync("/api/v1/code/run", new RunRequest("python", "print(1)", null, 2));
        blocked.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using (var doc = JsonDocument.Parse(await blocked.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RunnerUnavailable);
        }

        runnerHandler.CallCount.Should().Be(callsBeforeOpen,
            "once the circuit breaker opens, calls must fail fast without reaching the runner");
    }

    [Fact]
    public async Task RetryIsBounded()
    {
        // 1. Always failing AI endpoint -> exactly 1 initial call + 1 bounded retry = 2 calls
        var failingAiHandler = new CountingHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));

        await using (var app = CreateFactoryWithAiHandler(
            failingAiHandler, timeoutSeconds: 5, maxRetries: 1, retryDelayMs: 25, minThroughput: 20))
        {
            var (studentId, _) = await SeedStudentAndExerciseAsync(app);
            var client = CreateStudentClient(app, studentId);

            var resp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Help", language = "en" });
            resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            failingAiHandler.CallCount.Should().Be(2, "bounded retry policy must retry exactly once");
        }

        // 2. Transient failure on first attempt, succeeds on the single retry -> 200 OK
        var flakyRunnerHandler = new CountingHttpHandler((callNumber, _) =>
        {
            if (callNumber == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new RunResult(true, "Success", 0, "42\n", string.Empty, 12))
            };
            return Task.FromResult(ok);
        });

        await using (var app = CreateFactoryWithRunnerHandler(
            flakyRunnerHandler, maxRetries: 1, retryDelayMs: 25, minThroughput: 20))
        {
            var client = CreateStudentClient(app, Guid.NewGuid());
            var resp = await client.PostAsJsonAsync("/api/v1/code/run", new RunRequest("python", "print(42)", null, 2));
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var result = await resp.Content.ReadFromJsonAsync<RunResult>(TestJson.Options);
            result!.Success.Should().BeTrue();
            result.Stdout.Trim().Should().Be("42");
            flakyRunnerHandler.CallCount.Should().Be(2);
        }
    }

    private WebApplicationFactory<Program> CreateFactoryWithRunnerHandler(
        CountingHttpHandler handler,
        int timeoutSeconds = 5,
        int maxRetries = 1,
        int retryDelayMs = 20,
        int minThroughput = 5,
        int breakDurationSeconds = 30)
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Runner:BaseUrl"] = "https://runner.fake.local",
                    ["Runner:InternalKey"] = "f1-runner-key",
                    ["Runner:EnableLocalFallback"] = "false",
                    ["Runner:TimeoutSeconds"] = timeoutSeconds.ToString(),
                    ["Runner:MaxRetryAttempts"] = maxRetries.ToString(),
                    ["Runner:RetryDelayMs"] = retryDelayMs.ToString(),
                    ["Runner:CircuitBreakerMinimumThroughput"] = minThroughput.ToString(),
                    ["Runner:CircuitBreakerBreakDurationSeconds"] = breakDurationSeconds.ToString()
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(ICodeRunner), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = handler);
                });
            });
        });
    }

    private WebApplicationFactory<Program> CreateFactoryWithAiHandler(
        CountingHttpHandler handler,
        int timeoutSeconds = 5,
        int maxRetries = 1,
        int retryDelayMs = 20,
        int minThroughput = 5,
        int breakDurationSeconds = 30)
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "f1-ai-key",
                    ["AiService:TimeoutSeconds"] = timeoutSeconds.ToString(),
                    ["AiService:MaxRetryAttempts"] = maxRetries.ToString(),
                    ["AiService:RetryDelayMs"] = retryDelayMs.ToString(),
                    ["AiService:CircuitBreakerMinimumThroughput"] = minThroughput.ToString(),
                    ["AiService:CircuitBreakerBreakDurationSeconds"] = breakDurationSeconds.ToString()
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = handler);
                });
            });
        });
    }

    private static HttpClient CreateStudentClient(WebApplicationFactory<Program> app, Guid studentId)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");
        return client;
    }

    private static async Task<(Guid StudentId, Guid ExerciseId)> SeedStudentAndExerciseAsync(
        WebApplicationFactory<Program> app,
        string? authoredHint = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"f1_{studentId:N}@codebac.test",
            FullName = "F1 Student",
            Role = UserRole.Student,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة F1", TitleEn = $"F1 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة F1", TitleEn = "F1 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس F1", TitleEn = "F1 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "F1 Exercise",
            Description = "Print 5",
            SolutionCode = "print(5)",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.ExerciseTestCases.Add(new ExerciseTestCase
        {
            Id = Guid.NewGuid(),
            ExerciseId = exercise.Id,
            Input = string.Empty,
            ExpectedOutput = "5",
            IsHidden = false,
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        });

        if (!string.IsNullOrWhiteSpace(authoredHint))
        {
            db.Hints.Add(new Hint
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Content = authoredHint,
                HintNumber = 1,
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        return (studentId, exercise.Id);
    }

    private sealed class CountingHttpHandler : HttpMessageHandler
    {
        private readonly Func<int, CancellationToken, Task<HttpResponseMessage>> _responder;
        private int _calls;

        public CountingHttpHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public int CallCount => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _calls);
            return _responder(n, cancellationToken);
        }
    }
}
