using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class RateLimitTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public RateLimitTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Threshold()
    {
        await using var app = CreateFactoryWithRateLimits(aiStudentLimit: 3, aiElevatedLimit: 5, aiWindowSeconds: 60);
        var (studentId, _, _) = await SeedUsersAndLessonAsync(app);
        var client = CreateClient(app, studentId, "student");

        for (var i = 0; i < 3; i++)
        {
            var ok = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = $"Question {i}", language = "en" });
            ok.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var blocked = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Question 4", language = "en" });
        blocked.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        using (var doc = JsonDocument.Parse(await blocked.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RateLimitExceeded);
        }

        // DB-only tutor history reads do not consume or get blocked by the LLM quota
        var historyResp = await client.GetAsync("/api/v1/ai/tutor/history?page=1&pageSize=20");
        historyResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Existing code-run policy continues to enforce its threshold
        var codeClient = CreateClient(app, Guid.NewGuid(), "student");
        var codeStatuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            var r = await codeClient.PostAsJsonAsync("/api/v1/code/run", new RunRequest("python", "print(1)", null, 2));
            codeStatuses.Add(r.StatusCode);
        }

        codeStatuses.Count(s => s == HttpStatusCode.OK).Should().Be(10);
        codeStatuses.Count(s => s == HttpStatusCode.TooManyRequests).Should().Be(1);
    }

    [Fact]
    public async Task OnDemandReview_UsesAiRateLimitPolicy()
    {
        await using var app = CreateFactoryWithRateLimits(aiStudentLimit: 1, aiElevatedLimit: 2, aiWindowSeconds: 60);
        var (studentId, _, lessonId) = await SeedUsersAndLessonAsync(app);

        Guid exerciseId;
        Guid submissionId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lessonId,
                Title = "Review Limit Exercise",
                Description = "Print 1",
                StarterCode = "print(1)",
                SolutionCode = "print(1)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            var submission = new ExerciseSubmission
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                ExerciseId = exercise.Id,
                SubmittedCode = "print(2)",
                Status = SubmissionStatus.Completed,
                AttemptNumber = 1,
                IsCorrect = false,
                SubmittedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(exercise);
            db.ExerciseSubmissions.Add(submission);
            await db.SaveChangesAsync();
            exerciseId = exercise.Id;
            submissionId = submission.Id;
        }

        var client = CreateClient(app, studentId, "student");
        var first = await client.PostAsync(
            $"/api/v1/exercises/{exerciseId}/submissions/{submissionId}/review", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var limited = await client.PostAsync(
            $"/api/v1/exercises/{exerciseId}/submissions/{submissionId}/review", null);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.Contains("Retry-After").Should().BeTrue();
    }

    [Fact]
    public async Task RetryAfterHeader()
    {
        await using var app = CreateFactoryWithRateLimits(aiStudentLimit: 1, aiElevatedLimit: 2, aiWindowSeconds: 60);
        var (studentId, _, _) = await SeedUsersAndLessonAsync(app);
        var client = CreateClient(app, studentId, "student");

        var first = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "First call", language = "en" });
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var limited = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Second call", language = "en" });
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        limited.Headers.TryGetValues("Retry-After", out var retryValues).Should().BeTrue(
            "429 responses must include a Retry-After header");
        var retryHeader = retryValues!.Single();
        int.TryParse(retryHeader, out var retrySeconds).Should().BeTrue();
        retrySeconds.Should().BeInRange(1, 60);

        using var doc = JsonDocument.Parse(await limited.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RateLimitExceeded);
        doc.RootElement.GetProperty("retryAfterSeconds").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PerRoleKey()
    {
        await using var app = CreateFactoryWithRateLimits(aiStudentLimit: 2, aiElevatedLimit: 4, aiWindowSeconds: 60);
        var (student1Id, adminId, lessonId) = await SeedUsersAndLessonAsync(app);
        var (student2Id, _, _) = await SeedUsersAndLessonAsync(app);

        var student1Client = CreateClient(app, student1Id, "student");
        var student2Client = CreateClient(app, student2Id, "student");
        var adminClient = CreateClient(app, adminId, "admin");

        // Student 1 gets student threshold (2), 3rd is 429
        (await student1Client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "S1-1" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await student1Client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "S1-2" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await student1Client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "S1-3" }))
            .StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        // Student 2 has an isolated per-user partition and is unaffected
        (await student2Client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "S2-1" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Admin role gets elevated AI quota (4), 5th is 429 with Retry-After
        for (var i = 0; i < 4; i++)
        {
            var r = await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-questions", new
            {
                lessonId,
                count = 1
            });
            r.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var adminLimited = await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-questions", new
        {
            lessonId,
            count = 1
        });
        adminLimited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        adminLimited.Headers.Contains("Retry-After").Should().BeTrue();
    }

    private WebApplicationFactory<Program> CreateFactoryWithRateLimits(
        int aiStudentLimit,
        int aiElevatedLimit,
        int aiWindowSeconds)
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "",
                    ["RateLimiting:AiStudentPermitLimit"] = aiStudentLimit.ToString(),
                    ["RateLimiting:AiElevatedPermitLimit"] = aiElevatedLimit.ToString(),
                    ["RateLimiting:AiWindowSeconds"] = aiWindowSeconds.ToString()
                });
            });
        });
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> app, Guid userId, string role)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static async Task<(Guid StudentId, Guid AdminId, Guid LessonId)> SeedUsersAndLessonAsync(
        WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        db.Users.AddRange(
            new User
            {
                Id = studentId,
                Email = $"f2_stu_{studentId:N}@codebac.test",
                FullName = "F2 Student",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            },
            new User
            {
                Id = adminId,
                Email = $"f2_adm_{adminId:N}@codebac.test",
                FullName = "F2 Admin",
                Role = UserRole.Admin,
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

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة F2", TitleEn = $"F2 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة F2", TitleEn = "F2 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس F2", TitleEn = "F2 Lesson", Content = "Python control flow introduces if statements, elif branches, else fallbacks, and while loops.", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        return (studentId, adminId, lesson.Id);
    }
}

