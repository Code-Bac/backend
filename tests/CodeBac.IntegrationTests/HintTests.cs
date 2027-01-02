using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.IntegrationTests.Fakes;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class HintTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public HintTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private (WebApplicationFactory<Program> App, FakeAiService FakeAi) CreateHintFactory(bool registerFakeAi = true)
    {
        var fakeAi = new FakeAiService();
        var app = _factory.WithWebHostBuilder(builder =>
        {
            if (registerFakeAi)
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IAiService>();
                    services.AddSingleton<IAiService>(fakeAi);
                });
            }
        });
        return (app, fakeAi);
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

    private static async Task<(Guid StudentId, Exercise Exercise)> SeedExerciseAsync(
        CodeBacDbContext db,
        bool includeAuthoredHints)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b5_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "B5 Hint Student",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "B5 Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "B5 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "B5 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Hinted Exercise",
            Description = "Compute sum of two integers.",
            StarterCode = "a = int(input())",
            SolutionCode = "a = int(input())\nb = int(input())\nprint(a + b)",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);

        if (includeAuthoredHints)
        {
            db.Hints.Add(new Hint
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                HintNumber = 1,
                Content = "Authored Hint 1: Read both inputs with int(input()).",
                CreatedAt = DateTime.UtcNow
            });
            db.Hints.Add(new Hint
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                HintNumber = 2,
                Content = "Authored Hint 2: Print a + b.",
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        return (studentId, exercise);
    }

    [Fact]
    public async Task AiPath_ReturnsHint()
    {
        var (app, _) = CreateHintFactory();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: true);
        var client = CreateStudentClient(app, studentId);

        var resp = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.HintNumber.Should().Be(1);
        dto.HintsRemaining.Should().Be(1);
        dto.IsFallback.Should().BeFalse();
        dto.Content.Should().Contain("Hint 1:");
        dto.Content.Should().NotContain("Authored Hint 1");

        var rows = await db.StudentHintConsumptions.AsNoTracking()
            .Where(c => c.StudentId == studentId && c.ExerciseId == exercise.Id)
            .ToListAsync();
        rows.Should().ContainSingle();
        rows[0].HintNumber.Should().Be(1);
        rows[0].Status.Should().Be(HintConsumptionStatus.Consumed);
        rows[0].ConsumedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task FirstAndSecondDiffer()
    {
        var (app, _) = CreateHintFactory();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        var resp1 = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        var h1 = await resp1.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);

        var resp2 = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var h2 = await resp2.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);

        h1!.HintNumber.Should().Be(1);
        h2!.HintNumber.Should().Be(2);
        h2.Content.Should().NotBe(h1.Content);
    }

    [Fact]
    public async Task AiFailure_DoesNotBurnQuota()
    {
        var (app, fakeAi) = CreateHintFactory();
        await using var _ = app;
        fakeAi.ForceHintFailure = true;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        var failedResp = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        failedResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        var detail = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        detail!.HintsUsed.Should().Be(0, "a failed hint must not burn quota");

        var refunded = await db.StudentHintConsumptions.AsNoTracking()
            .Where(c => c.StudentId == studentId && c.ExerciseId == exercise.Id)
            .ToListAsync();
        refunded.Should().ContainSingle();
        refunded[0].Status.Should().Be(HintConsumptionStatus.Refunded);
        refunded[0].ConsumedAt.Should().BeNull();
    }

    [Fact]
    public async Task ThirdRequest_Returns409()
    {
        var (app, _) = CreateHintFactory();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        (await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var third = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        third.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await third.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.HintLimitReached);
    }

    [Fact]
    public async Task AiFailure_UsesAuthoredHint()
    {
        var (app, fakeAi) = CreateHintFactory();
        await using var _ = app;
        fakeAi.ForceHintFailure = true;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: true);
        var client = CreateStudentClient(app, studentId);

        var resp1 = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto1 = await resp1.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto1!.HintNumber.Should().Be(1);
        dto1.IsFallback.Should().BeTrue();
        dto1.Content.Should().Contain("Authored Hint 1");
    }

    [Fact]
    public async Task BothMissing_Returns503()
    {
        // Unconfigured AiServiceClient (AiService:BaseUrl empty) + no authored HINTS rows
        var (app, _) = CreateHintFactory(registerFakeAi: false);
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        var resp = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.AiUnavailable);
    }

    [Fact]
    public async Task Refund_AllowsRetry()
    {
        var (app, fakeAi) = CreateHintFactory();
        await using var _ = app;
        fakeAi.ForceHintFailure = true;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        var key = Guid.NewGuid().ToString("N");

        // First call reserves hint 1 -> AI fails -> refunded with 503 (key not cached)
        using var reqFail = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exercise.Id}/hints");
        reqFail.Headers.Add("Idempotency-Key", key);
        var failed = await client.SendAsync(reqFail);
        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        // AI recovers -> retrying with same Idempotency-Key succeeds and still delivers hint 1
        fakeAi.ForceHintFailure = false;
        using var reqRetry = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exercise.Id}/hints");
        reqRetry.Headers.Add("Idempotency-Key", key);
        var retry1 = await client.SendAsync(reqRetry);
        retry1.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto1 = await retry1.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto1!.HintNumber.Should().Be(1);
        dto1.HintsRemaining.Should().Be(1);

        // Replaying the succeeded request with the same Idempotency-Key does not consume hint 2
        using var reqReplay = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exercise.Id}/hints");
        reqReplay.Headers.Add("Idempotency-Key", key);
        var replay1 = await client.SendAsync(reqReplay);
        replay1.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayDto = await replay1.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        replayDto!.HintNumber.Should().Be(1);

        var next2 = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        next2.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto2 = await next2.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto2!.HintNumber.Should().Be(2);
        dto2.HintsRemaining.Should().Be(0);
        // Also verify reclaiming missing slot 1 when slot 2 is already Consumed reports HintsRemaining == 0
        var (student2, exercise2) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        db.StudentHintConsumptions.Add(new StudentHintConsumption
        {
            Id = Guid.NewGuid(),
            StudentId = student2,
            ExerciseId = exercise2.Id,
            HintNumber = 2,
            Status = HintConsumptionStatus.Consumed,
            ConsumedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client2 = CreateStudentClient(app, student2);
        var reclaimResp = await client2.PostAsync($"/api/v1/exercises/{exercise2.Id}/hints", null);
        reclaimResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var reclaimDto = await reclaimResp.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        reclaimDto!.HintNumber.Should().Be(1);
        reclaimDto.HintsRemaining.Should().Be(0);
    }

    [Fact]
    public async Task ThreeConcurrentRequests_OnlyTwoConsume()
    {
        var (app, _) = CreateHintFactory();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(2);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1);

        var okHints = new List<HintResponseDto>();
        foreach (var r in responses.Where(r => r.StatusCode == HttpStatusCode.OK))
        {
            okHints.Add((await r.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options))!);
        }

        okHints.Select(h => h.HintNumber).OrderBy(n => n).Should().Equal(1, 2);

        var rows = await db.StudentHintConsumptions.AsNoTracking()
            .Where(c => c.StudentId == studentId && c.ExerciseId == exercise.Id
                        && c.Status == HintConsumptionStatus.Consumed)
            .OrderBy(c => c.HintNumber)
            .ToListAsync();
        rows.Select(r => r.HintNumber).Should().Equal(1, 2);
    }

    [Fact]
    public async Task HintCount_IsExposed()
    {
        var (app, _) = CreateHintFactory();
        await using var _ = app;
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client = CreateStudentClient(app, studentId);

        // Seed unrelated AI_INTERACTIONS rows with old prompt pattern to prove hint count comes from STUDENT_HINT_CONSUMPTIONS
        db.AiInteractions.Add(new AiInteraction
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            LessonId = exercise.LessonId,
            InteractionType = AiInteractionType.Hint,
            Prompt = $"HINT_REQUEST:{exercise.Id}",
            Response = "legacy row",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var initial = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        initial!.HintsUsed.Should().Be(0, "hint counts must come from STUDENT_HINT_CONSUMPTIONS, not AI_INTERACTIONS");

        (await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var afterOne = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        afterOne!.HintsUsed.Should().Be(1);

        (await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var afterTwo = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        afterTwo!.HintsUsed.Should().Be(2);
    }

    [Fact]
    public async Task GatewayExplicitFallback_UsesAuthoredHintCleanly()
    {
        var fakeHandler = new FakeAiHandler
        {
            HintResponseOverride = new CodeBac.Application.DTOs.Ai.HintResponseDto(string.Empty, IsFallback: true)
        };

        await using var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "test-internal-key",
                    ["AiService:TimeoutSeconds"] = "5"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = fakeHandler);
                });
            });
        });

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var (studentId, exercise) = await SeedExerciseAsync(db, includeAuthoredHints: true);
        var client = CreateStudentClient(app, studentId);

        var resp = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto!.HintNumber.Should().Be(1);
        dto.IsFallback.Should().BeTrue();
        dto.Content.Should().Contain("Authored Hint 1");

        var aiCall = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/internal/hint").Subject;
        using var reqDoc = JsonDocument.Parse(aiCall.Body!);
        reqDoc.RootElement.GetProperty("replyLanguage").GetString().Should().Be("ar");
    }

    [Fact]
    public async Task AiHintWithSolutionLeak_FallsBackToAuthoredHint()
    {
        var (app, fakeAi) = CreateHintFactory();
        await using var _ = app;
        fakeAi.HintResponseOverride = new CodeBac.Application.DTOs.Ai.HintResponseDto(
            "Here is the answer:\n```python\nprint(a + b)\n```",
            IsFallback: false);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        // 1. With authored hint -> falls back safely to authored hint
        var (student1, exercise1) = await SeedExerciseAsync(db, includeAuthoredHints: true);
        var client1 = CreateStudentClient(app, student1);
        var resp1 = await client1.PostAsync($"/api/v1/exercises/{exercise1.Id}/hints", null);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto1 = await resp1.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto1!.IsFallback.Should().BeTrue();
        dto1.Content.Should().Contain("Authored Hint 1");
        fakeAi.LastHintRequest!.ReplyLanguage.Should().Be("ar");

        // 2. Unfenced normalized exact match of exercise.SolutionCode -> also falls back safely
        fakeAi.HintResponseOverride = new CodeBac.Application.DTOs.Ai.HintResponseDto(
            "Just write a = int(input())   b = int(input()) print(a + b) to pass.",
            IsFallback: false);
        var (student3, exercise3) = await SeedExerciseAsync(db, includeAuthoredHints: true);
        var client3 = CreateStudentClient(app, student3);
        var resp3 = await client3.PostAsync($"/api/v1/exercises/{exercise3.Id}/hints", null);
        resp3.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto3 = await resp3.Content.ReadFromJsonAsync<HintResponseDto>(TestJson.Options);
        dto3!.IsFallback.Should().BeTrue();
        dto3.Content.Should().Contain("Authored Hint 1");

        // 3. Without authored hint -> returns 503 and refunds quota without burning slot
        var (student2, exercise2) = await SeedExerciseAsync(db, includeAuthoredHints: false);
        var client2 = CreateStudentClient(app, student2);
        var resp2 = await client2.PostAsync($"/api/v1/exercises/{exercise2.Id}/hints", null);
        resp2.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        var detail2 = await client2.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise2.Id}", TestJson.Options);
        detail2!.HintsUsed.Should().Be(0);
    }
}

