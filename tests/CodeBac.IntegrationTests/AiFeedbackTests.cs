using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CodeBac.IntegrationTests;

public class AiFeedbackTests : IClassFixture<TestWebApplicationFactory>
{
    private const string ValidSumCode = "a = int(input())\nb = int(input())\nprint(a + b)";
    private const string WrongSumCode = "a = int(input())\nb = int(input())\nprint(a - b)";

    private readonly TestWebApplicationFactory _factory;

    public AiFeedbackTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private sealed class SpyAiFeedbackQueue : IAiFeedbackQueue
    {
        private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();
        public ConcurrentQueue<Guid> EnqueuedIds { get; } = new();

        public void Enqueue(Guid submissionId)
        {
            EnqueuedIds.Enqueue(submissionId);
            _channel.Writer.TryWrite(submissionId);
        }

        public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) =>
            _channel.Reader.ReadAllAsync(ct);
    }

    private (WebApplicationFactory<Program> App, SpyAiFeedbackQueue Queue, FakeAiService AiService)
        CreateIsolatedFactory(bool runWorker = false)
    {
        var spyQueue = new SpyAiFeedbackQueue();
        var fakeAi = new FakeAiService();

        var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAiFeedbackQueue>();
                services.AddSingleton<IAiFeedbackQueue>(spyQueue);

                services.RemoveAll<IAiService>();
                services.AddSingleton<IAiService>(fakeAi);

                if (!runWorker)
                {
                    var workerDescriptor = services.FirstOrDefault(
                        d => d.ServiceType == typeof(IHostedService)
                             && d.ImplementationType == typeof(AiFeedbackWorker));
                    if (workerDescriptor is not null)
                    {
                        services.Remove(workerDescriptor);
                    }
                }
            });
        });

        return (app, spyQueue, fakeAi);
    }

    private static HttpClient CreateStudentClient(WebApplicationFactory<Program> app, Guid studentId)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");
        return client;
    }

    private static async Task<(Guid StudentId, Exercise Exercise)> SeedExerciseAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b4_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "B4 Student",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "B4 Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "B4 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "B4 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Sum Two Numbers",
            Description = "Print a + b",
            StarterCode = "a = int(input())\nb = int(input())",
            SolutionCode = ValidSumCode,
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
            Input = "2\n3\n",
            ExpectedOutput = "5",
            IsHidden = false,
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
        return (studentId, exercise);
    }

    [Fact]
    public async Task WrongSubmission_DoesNotEnqueue()
    {
        var (app, spyQueue, _) = CreateIsolatedFactory(runWorker: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId);

        var resp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(WrongSumCode));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        dto!.IsCorrect.Should().BeFalse();

        spyQueue.EnqueuedIds.Should().NotContain(dto.SubmissionId,
            "failing submissions must never trigger AI code review");

        var submission = await db.ExerciseSubmissions.AsNoTracking()
            .SingleAsync(s => s.Id == dto.SubmissionId);
        submission.AiFeedback.Should().BeNull();
    }

    [Fact]
    public async Task WrongSubmission_OnDemandReview_EnqueuesOnce()
    {
        var (app, spyQueue, _) = CreateIsolatedFactory(runWorker: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId);

        var resp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(WrongSumCode));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        dto!.IsCorrect.Should().BeFalse();
        spyQueue.EnqueuedIds.Should().BeEmpty("incorrect submissions must not auto-trigger AI review");

        var first = await client.PostAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{dto.SubmissionId}/review", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstDto = await first.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        firstDto!.Status.Should().Be("pending");
        spyQueue.EnqueuedIds.Count(id => id == dto.SubmissionId).Should().Be(1);

        var second = await client.PostAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{dto.SubmissionId}/review", null);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondDto = await second.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        secondDto!.Status.Should().Be("pending");
        spyQueue.EnqueuedIds.Count(id => id == dto.SubmissionId).Should().Be(1,
            "repeated requests must be single-flight and must not enqueue another job");

        var submission = await db.ExerciseSubmissions.AsNoTracking()
            .SingleAsync(s => s.Id == dto.SubmissionId);
        submission.AiFeedback.Should().Be("PENDING");
    }

    [Fact]
    public async Task WrongSubmission_OnDemandReview_DoesNotReviveExhaustedFeedback()
    {
        var (app, spyQueue, _) = CreateIsolatedFactory(runWorker: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db);
        var exhausted = new ExerciseSubmission
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExerciseId = exercise.Id,
            SubmittedCode = WrongSumCode,
            Status = SubmissionStatus.Completed,
            AttemptNumber = 1,
            IsCorrect = false,
            AiFeedback = ExerciseSubmission.AiFeedbackUnavailable,
            AiRetryCount = ExerciseSubmission.MaxAiRetries,
            SubmittedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        db.ExerciseSubmissions.Add(exhausted);
        await db.SaveChangesAsync();

        var client = CreateStudentClient(app, studentId);
        var resp = await client.PostAsync(
            $"/api/v1/exercises/{exercise.Id}/submissions/{exhausted.Id}/review", null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        dto!.Status.Should().Be("unavailable");

        spyQueue.EnqueuedIds.Should().BeEmpty();
        var stored = await db.ExerciseSubmissions.AsNoTracking().SingleAsync(s => s.Id == exhausted.Id);
        stored.AiFeedback.Should().Be(ExerciseSubmission.AiFeedbackUnavailable);
        stored.AiRetryCount.Should().Be(ExerciseSubmission.MaxAiRetries);
    }

    [Fact]
    public async Task CorrectSubmission_EnqueuesOnce()
    {
        var (app, spyQueue, _) = CreateIsolatedFactory(runWorker: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId);

        var resp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest(ValidSumCode));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        dto!.IsCorrect.Should().BeTrue();

        spyQueue.EnqueuedIds.Count(id => id == dto.SubmissionId).Should().Be(1);

        var submission = await db.ExerciseSubmissions.AsNoTracking()
            .SingleAsync(s => s.Id == dto.SubmissionId);
        submission.AiFeedback.Should().Be("PENDING");
    }

    [Fact]
    public async Task Retry_DoesNotDuplicate()
    {
        var (app, spyQueue, _) = CreateIsolatedFactory(runWorker: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db);
        var client = CreateStudentClient(app, studentId);

        var key = Guid.NewGuid().ToString("N");
        var body = new SubmitExerciseRequest(ValidSumCode);

        using var req1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exercise.Id}/submit")
        {
            Content = JsonContent.Create(body)
        };
        req1.Headers.Add("Idempotency-Key", key);
        var resp1 = await client.SendAsync(req1);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto1 = await resp1.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);

        using var req2 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exercise.Id}/submit")
        {
            Content = JsonContent.Create(body)
        };
        req2.Headers.Add("Idempotency-Key", key);
        var resp2 = await client.SendAsync(req2);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto2 = await resp2.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);

        dto2!.SubmissionId.Should().Be(dto1!.SubmissionId);
        spyQueue.EnqueuedIds.Count(id => id == dto1.SubmissionId).Should().Be(1);
    }

    [Fact]
    public async Task Worker_RecordsFinalState()
    {
        var (app, spyQueue, fakeAi) = CreateIsolatedFactory(runWorker: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var worker = ActivatorUtilities.CreateInstance<AiFeedbackWorker>(app.Services);

        // Drain any leftover jobs from other fixture classes in the shared database.
        while (await worker.ProcessNextJobAsync()) { }

        // 1. Success path: worker writes final review text and is idempotent on subsequent runs
        var (student1, exercise1) = await SeedExerciseAsync(db);
        var client1 = CreateStudentClient(app, student1);

        var okResp = await client1.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise1.Id}/submit",
            new SubmitExerciseRequest(ValidSumCode));
        okResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var okDto = await okResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        spyQueue.EnqueuedIds.Should().Contain(okDto!.SubmissionId);

        (await worker.ProcessNextJobAsync()).Should().BeTrue();
        (await worker.ProcessNextJobAsync()).Should().BeFalse("completed job must never be reclaimed");

        var succeededRow = await db.ExerciseSubmissions.AsNoTracking()
            .SingleAsync(s => s.Id == okDto.SubmissionId);
        succeededRow.AiFeedback.Should().Contain("Good structure");
        succeededRow.AiRetryCount.Should().Be(1);
        succeededRow.AiLeaseToken.Should().BeNull();
        succeededRow.AiLeaseUntil.Should().BeNull();

        // 2. Failure path: retries up to MaxAiRetries and records FEEDBACK_UNAVAILABLE
        fakeAi.ForceCodeReviewFailure = true;
        var (student2, exercise2) = await SeedExerciseAsync(db);
        var client2 = CreateStudentClient(app, student2);

        var failResp = await client2.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise2.Id}/submit",
            new SubmitExerciseRequest(ValidSumCode));
        failResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var failDto = await failResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);

        for (var attempt = 1; attempt <= ExerciseSubmission.MaxAiRetries; attempt++)
        {
            (await worker.ProcessNextJobAsync()).Should().BeTrue();
        }
        (await worker.ProcessNextJobAsync()).Should().BeFalse("exhausted job must stop retrying");

        var exhaustedRow = await db.ExerciseSubmissions.AsNoTracking()
            .SingleAsync(s => s.Id == failDto!.SubmissionId);
        exhaustedRow.AiRetryCount.Should().Be(ExerciseSubmission.MaxAiRetries);
        exhaustedRow.AiFeedback.Should().Be(ExerciseSubmission.AiFeedbackUnavailable);
        exhaustedRow.AiLeaseToken.Should().BeNull();
        exhaustedRow.AiLeaseUntil.Should().BeNull();
    }
}

