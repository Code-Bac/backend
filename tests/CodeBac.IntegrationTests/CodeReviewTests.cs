using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.BackgroundJobs;
using CodeBac.Infrastructure.Persistence;
using CodeBac.IntegrationTests.Fakes;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class CodeReviewTests : IClassFixture<TestWebApplicationFactory>
{
    private const string ValidSumCode = "a = int(input())\nb = int(input())\nprint(a + b)";
    private const string WrongSumCode = "a = int(input())\nb = int(input())\nprint(a - b)";

    private readonly TestWebApplicationFactory _factory;

    public CodeReviewTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EndToEnd_WithFakeAi()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler, internalKey: "d4-internal-key");
        var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);
        await DrainPendingJobsAsync(worker);
        fakeHandler.CapturedRequests.Clear();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);

        var client = CreateStudentClient(app, studentId, studentEmail);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(ValidSumCode));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        submitDto!.IsCorrect.Should().BeTrue();

        (await worker.ProcessNextJobAsync()).Should().BeTrue();
        (await worker.ProcessNextJobAsync()).Should().BeFalse();

        var reviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
        reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        reviewDto.Should().NotBeNull();
        reviewDto!.SubmissionId.Should().Be(submitDto.SubmissionId);
        reviewDto.ExerciseId.Should().Be(exercise.Id);
        reviewDto.Status.Should().Be("available");
        reviewDto.Feedback.Should().Contain("Good structure");

        var aiCall = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/internal/code-review").Subject;
        aiCall.InternalKey.Should().Be("d4-internal-key");
        aiCall.Body.Should().NotBeNullOrWhiteSpace();
        aiCall.Body.Should().NotContain(studentEmail, "student PII must never be sent to AI code review");
        aiCall.Body.Should().NotContain("D4 Student", "student name must never be sent to AI code review");

        using var doc = JsonDocument.Parse(aiCall.Body!);
        doc.RootElement.GetProperty("language").GetString().Should().Be("python");
        doc.RootElement.GetProperty("sourceCode").GetString().Should().Be(ValidSumCode);
        var testResults = doc.RootElement.GetProperty("testResults");
        testResults.GetArrayLength().Should().Be(2);
        testResults[0].GetProperty("isHidden").GetBoolean().Should().BeFalse();
        testResults[0].GetProperty("input").GetString().Should().Be("2\n3\n");
        testResults[0].GetProperty("passed").GetBoolean().Should().BeTrue();
        testResults[1].GetProperty("isHidden").GetBoolean().Should().BeTrue();
        testResults[1].GetProperty("input").ValueKind.Should().Be(JsonValueKind.Null,
            "hidden test case inputs must not be leaked to the AI service");
    }

    [Fact]
    public async Task PendingToAvailable()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);
        await DrainPendingJobsAsync(worker);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);

        var client = CreateStudentClient(app, studentId, studentEmail);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(ValidSumCode));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        submitDto!.IsCorrect.Should().BeTrue();

        // Before worker executes: pending with null feedback
        var beforeReviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
        beforeReviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var beforeReview = await beforeReviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        beforeReview!.Status.Should().Be("pending");
        beforeReview.Feedback.Should().BeNull();

        var beforeSubResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}");
        beforeSubResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var beforeSub = await beforeSubResp.Content.ReadFromJsonAsync<SubmissionHistoryItemDto>(TestJson.Options);
        beforeSub!.ReviewState.Should().Be("pending");

        // Worker runs -> transitions to available
        (await worker.ProcessNextJobAsync()).Should().BeTrue();

        var afterReviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
        afterReviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterReview = await afterReviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        afterReview!.Status.Should().Be("available");
        afterReview.Feedback.Should().NotBeNullOrWhiteSpace();

        var afterSubResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}");
        afterSubResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterSub = await afterSubResp.Content.ReadFromJsonAsync<SubmissionHistoryItemDto>(TestJson.Options);
        afterSub!.ReviewState.Should().Be("available");
    }

    [Fact]
    public async Task Failure_Unavailable()
    {
        // 1. Configured AI returns 503 -> submission succeeds, retries exhaust, C2 returns unavailable
        var fakeHandler = new FakeAiHandler { ForceCodeReviewFailure = true };
        await using (var app = CreateFactoryWithFakeAi(fakeHandler))
        {
            var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);
            await DrainPendingJobsAsync(worker);

            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);
            var client = CreateStudentClient(app, studentId, studentEmail);

            var submitResp = await client.PostAsJsonAsync(
                $"/api/v1/exercises/{exercise.Id}/submit",
                new SubmitExerciseRequest(ValidSumCode));
            submitResp.StatusCode.Should().Be(HttpStatusCode.OK, "AI failure must never fail exercise submission");
            var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
            submitDto!.IsCorrect.Should().BeTrue();

            for (var attempt = 1; attempt <= ExerciseSubmission.MaxAiRetries; attempt++)
            {
                (await worker.ProcessNextJobAsync()).Should().BeTrue();
            }
            (await worker.ProcessNextJobAsync()).Should().BeFalse();

            var reviewResp = await client.GetAsync(
                $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
            reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
            reviewDto!.Status.Should().Be("unavailable");
            reviewDto.Feedback.Should().BeNull();
        }

        // 2. Unconfigured AI (BaseUrl empty) -> worker records unavailable rather than leaking fallback text as available
        await using (var unconfiguredApp = CreateFactoryWithUnconfiguredAi())
        {
            var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(unconfiguredApp.Services);
            await DrainPendingJobsAsync(worker);

            using var scope = unconfiguredApp.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);
            var client = CreateStudentClient(unconfiguredApp, studentId, studentEmail);

            var submitResp = await client.PostAsJsonAsync(
                $"/api/v1/exercises/{exercise.Id}/submit",
                new SubmitExerciseRequest(ValidSumCode));
            submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
            submitDto!.IsCorrect.Should().BeTrue();

            (await worker.ProcessNextJobAsync()).Should().BeTrue();

            var reviewResp = await client.GetAsync(
                $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
            reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
            reviewDto!.Status.Should().Be("unavailable");
            reviewDto.Feedback.Should().BeNull();
        }
    }

    [Fact]
    public async Task WrongSubmission_NoFeedback()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);
        await DrainPendingJobsAsync(worker);
        fakeHandler.CapturedRequests.Clear();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId, studentEmail);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(WrongSumCode));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        submitDto!.IsCorrect.Should().BeFalse();

        (await worker.ProcessNextJobAsync()).Should().BeFalse("wrong submissions must never be claimed for AI review");
        fakeHandler.CapturedRequests.Should().NotContain(r => r.Path == "/internal/code-review");

        var stored = await db.ExerciseSubmissions.AsNoTracking()
            .SingleAsync(s => s.Id == submitDto.SubmissionId);
        stored.AiFeedback.Should().BeNull();

        var reviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
        reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        reviewDto!.Status.Should().Be("unavailable");
        reviewDto.Feedback.Should().BeNull();
    }

    [Fact]
    public async Task WrongSubmission_OnDemandReview_IsSingleFlightAndAvailableAfterWorker()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);
        await DrainPendingJobsAsync(worker);
        fakeHandler.CapturedRequests.Clear();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId, studentEmail);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(WrongSumCode));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        submitDto!.IsCorrect.Should().BeFalse();

        // Before on-demand request: wrong submission stays unrequested and unclaimed.
        (await worker.ProcessNextJobAsync()).Should().BeFalse();
        fakeHandler.CapturedRequests.Should().BeEmpty();

        // First on-demand request transitions wrong row to PENDING and returns pending.
        var firstRequest = await client.PostAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review", null);
        firstRequest.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstDto = await firstRequest.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        firstDto!.Status.Should().Be("pending");

        // Repeated on-demand requests are no-ops and do not enqueue extra jobs.
        var secondRequest = await client.PostAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review", null);
        secondRequest.StatusCode.Should().Be(HttpStatusCode.OK);
        (await secondRequest.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options))!.Status
            .Should().Be("pending");

        fakeHandler.CapturedRequests.Should().BeEmpty("no LLM call happens until the worker claims the job");

        // Worker claims and reviews the incorrect submission once.
        (await worker.ProcessNextJobAsync()).Should().BeTrue();
        (await worker.ProcessNextJobAsync()).Should().BeFalse();

        var aiCall = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/internal/code-review").Subject;
        using (var reqDoc = JsonDocument.Parse(aiCall.Body!))
        {
            reqDoc.RootElement.GetProperty("sourceCode").GetString().Should().Be(WrongSumCode);
        }

        var reviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review");
        reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        reviewDto!.Status.Should().Be("available");
        reviewDto.Feedback.Should().Contain("Good structure");

        // History/detail endpoints no longer mask incorrect submissions as unavailable.
        var detailResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}");
        var detail = await detailResp.Content.ReadFromJsonAsync<SubmissionHistoryItemDto>(TestJson.Options);
        detail!.ReviewState.Should().Be("available");

        var history = await client.GetFromJsonAsync<PagedResult<SubmissionHistoryItemDto>>(
            $"/api/v1/exercises/{exercise.Id}/submissions?page=1&pageSize=20", TestJson.Options);
        history!.Items.Single(i => i.SubmissionId == submitDto.SubmissionId).ReviewState.Should().Be("available");

        // Requesting again after completion returns existing feedback without another LLM call.
        var afterRequest = await client.PostAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto.SubmissionId}/review", null);
        afterRequest.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterDto = await afterRequest.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        afterDto!.Status.Should().Be("available");
        afterDto.Feedback.Should().Contain("Good structure");
        (await worker.ProcessNextJobAsync()).Should().BeFalse();
        fakeHandler.CapturedRequests.Count(r => r.Path == "/internal/code-review").Should().Be(1);
    }

    [Fact]
    public async Task StructuredReview_RoundTripsLooksCorrectSuggestionsAndSyntaxError()
    {
        var fakeHandler = new FakeAiHandler
        {
            CodeReviewResponseOverride = new CodeReviewResponseDto(
                Feedback: "Good logic, with a few small readability tips.",
                LooksCorrect: true,
                Suggestions:
                [
                    new CodeReviewSuggestionDto("Suggestion 1", "Why 1", "    print(total)\n"),
                    new CodeReviewSuggestionDto("Suggestion 2", "Why 2"),
                    new CodeReviewSuggestionDto("Suggestion 3", "Why 3"),
                    new CodeReviewSuggestionDto("Suggestion 4 (capped)", "Why 4")
                ],
                SyntaxError: "SyntaxError: missing parenthesis")
        };

        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);
        await DrainPendingJobsAsync(worker);
        fakeHandler.CapturedRequests.Clear();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId, studentEmail);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(ValidSumCode));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitDto = await submitResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);

        (await worker.ProcessNextJobAsync()).Should().BeTrue();

        var aiCall = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/internal/code-review").Subject;
        using (var reqDoc = JsonDocument.Parse(aiCall.Body!))
        {
            reqDoc.RootElement.GetProperty("replyLanguage").GetString().Should().Be("ar");
        }

        var reviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submitDto!.SubmissionId}/review");
        reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        reviewDto!.Status.Should().Be("available");
        reviewDto.Feedback.Should().Be("Good logic, with a few small readability tips.");
        reviewDto.LooksCorrect.Should().BeTrue();
        reviewDto.SyntaxError.Should().Be("SyntaxError: missing parenthesis");
        reviewDto.Suggestions.Should().HaveCount(3);
        reviewDto.Suggestions![0].Example.Should().Be("    print(total)");
        reviewDto.Suggestions.Select(s => s.Title).Should().Equal("Suggestion 1", "Suggestion 2", "Suggestion 3");
    }

    [Fact]
    public async Task LegacyPlainTextFeedback_RemainsBackwardsCompatible()
    {
        await using var app = CreateFactoryWithFakeAi(new FakeAiHandler());
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, studentEmail, exercise) = await SeedExerciseAsync(db);

        var submission = new ExerciseSubmission
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExerciseId = exercise.Id,
            SubmittedCode = ValidSumCode,
            Status = SubmissionStatus.Completed,
            IsCorrect = true,
            AiFeedback = "Legacy plain-text feedback stored before AI-3.",
            SubmittedAt = DateTime.UtcNow
        };
        db.ExerciseSubmissions.Add(submission);
        await db.SaveChangesAsync();

        var client = CreateStudentClient(app, studentId, studentEmail);
        var reviewResp = await client.GetAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{submission.Id}/review");
        reviewResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var reviewDto = await reviewResp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        reviewDto!.Status.Should().Be("available");
        reviewDto.Feedback.Should().Be("Legacy plain-text feedback stored before AI-3.");
        reviewDto.LooksCorrect.Should().BeNull();
        reviewDto.Suggestions.Should().BeNull();
        reviewDto.SyntaxError.Should().BeNull();
    }

    private WebApplicationFactory<Program> CreateFactoryWithFakeAi(
        FakeAiHandler handler,
        string internalKey = "test-internal-key")
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = internalKey,
                    ["AiService:TimeoutSeconds"] = "5"
                });
            });

            builder.ConfigureServices(services =>
            {
                RemoveBackgroundWorker(services);
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = handler);
                });
            });
        });
    }

    private WebApplicationFactory<Program> CreateFactoryWithUnconfiguredAi()
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "",
                    ["AiService:InternalKey"] = ""
                });
            });

            builder.ConfigureServices(RemoveBackgroundWorker);
        });
    }

    private static void RemoveBackgroundWorker(IServiceCollection services)
    {
        var workerDescriptor = services.FirstOrDefault(
            d => d.ServiceType == typeof(IHostedService)
                 && d.ImplementationType == typeof(AiFeedbackWorker));
        if (workerDescriptor is not null)
        {
            services.Remove(workerDescriptor);
        }
    }

    private static async Task DrainPendingJobsAsync(AiFeedbackWorker worker)
    {
        while (await worker.ProcessNextJobAsync()) { }
    }

    private static HttpClient CreateStudentClient(WebApplicationFactory<Program> app, Guid studentId, string email)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");
        client.DefaultRequestHeaders.Add("X-Test-Email", email);
        return client;
    }

    private static async Task<(Guid StudentId, string Email, Exercise Exercise)> SeedExerciseAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        var email = $"d4_{studentId:N}@codebac.org";
        db.Users.Add(new User
        {
            Id = studentId,
            Email = email,
            Role = UserRole.Student,
            FullName = "D4 Student",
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

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة D4", TitleEn = "D4 Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة D4", TitleEn = "D4 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس D4", TitleEn = "D4 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "D4 Sum Two Numbers",
            Description = "Read two integers and print their sum.",
            StarterCode = "a = int(input())\nb = int(input())",
            SolutionCode = ValidSumCode,
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.ExerciseTestCases.AddRange(
            new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "2\n3\n",
                ExpectedOutput = "5",
                IsHidden = false,
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            },
            new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "10\n20\n",
                ExpectedOutput = "30",
                IsHidden = true,
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            });

        await db.SaveChangesAsync();
        return (studentId, email, exercise);
    }
}

