using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class OpenApiContractTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public OpenApiContractTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private static readonly (string Method, string Path)[] SpecEndpointMatrix =
    [
        // Health
        ("GET", "/health"),
        ("GET", "/api/v1/health"),

        // Auth (§15.5 — GET /auth/google is deferred DEF-1)
        ("POST", "/api/v1/auth/register/student"),
        ("POST", "/api/v1/auth/register/parent"),
        ("POST", "/api/v1/auth/verify-email"),
        ("GET", "/api/v1/auth/confirm-email"),
        ("POST", "/api/v1/auth/resend-verification"),
        ("POST", "/api/v1/auth/resend-confirmation"),
        ("POST", "/api/v1/auth/login"),
        ("POST", "/api/v1/auth/refresh"),
        ("POST", "/api/v1/auth/logout"),
        ("POST", "/api/v1/auth/forgot-password"),
        ("POST", "/api/v1/auth/reset-password"),
        ("POST", "/api/v1/auth/change-password"),

        // Users
        ("GET", "/api/v1/users/me"),
        ("GET", "/api/v1/users/me/dashboard"),
        ("PUT", "/api/v1/users/profile"),
        ("GET", "/api/v1/users/me/linking-code"),
        ("POST", "/api/v1/users/me/linking-code/regenerate"),
        ("DELETE", "/api/v1/users/me"),

        // Curriculum & Lessons
        ("GET", "/api/v1/subjects"),
        ("GET", "/api/v1/subjects/{id}/units"),
        ("GET", "/api/v1/lessons/{id}"),
        ("PATCH", "/api/v1/lessons/{id}/progress"),
        ("GET", "/api/v1/lessons/{id}/summary"),

        // Glossary
        ("GET", "/api/v1/glossary"),
        ("GET", "/api/v1/glossary/{id}"),

        // Exercises & Code
        ("GET", "/api/v1/exercises/{id}"),
        ("POST", "/api/v1/exercises/{id}/submit"),
        ("GET", "/api/v1/exercises/{id}/submissions"),
        ("GET", "/api/v1/exercises/{id}/submissions/{submissionId}"),
        ("GET", "/api/v1/exercises/{id}/submissions/{submissionId}/review"),
        ("POST", "/api/v1/exercises/{id}/submissions/{submissionId}/review"),
        ("POST", "/api/v1/exercises/{id}/hints"),
        ("GET", "/api/v1/exercises/{id}/solution"),
        ("POST", "/api/v1/code/run"),
        ("GET", "/api/v1/code/languages"),

        // Quizzes
        ("GET", "/api/v1/quizzes"),
        ("GET", "/api/v1/quizzes/{id}"),
        ("POST", "/api/v1/quizzes/{id}/attempts"),
        ("POST", "/api/v1/quizzes/{id}/start"),
        ("PUT", "/api/v1/quizzes/{id}/attempts/{attemptId}/answers"),
        ("POST", "/api/v1/quizzes/{id}/attempts/{attemptId}/submit"),
        ("GET", "/api/v1/quizzes/{id}/attempts/{attemptId}"),

        // Mock exams
        ("GET", "/api/v1/mock-exams"),
        ("GET", "/api/v1/mock-exams/{id}"),
        ("POST", "/api/v1/mock-exams/{id}/attempts"),
        ("POST", "/api/v1/mock-exams/{id}/start"),
        ("POST", "/api/v1/mock-exams/{id}/attempts/{attemptId}/submit"),
        ("GET", "/api/v1/mock-exams/{id}/attempts/{attemptId}"),

        // Progress & Recommendations
        ("GET", "/api/v1/progress/overview"),
        ("GET", "/api/v1/progress/summary"),
        ("GET", "/api/v1/progress/weak-topics"),
        ("GET", "/api/v1/recommendations"),

        // AI
        ("POST", "/api/v1/ai/tutor"),
        ("GET", "/api/v1/ai/tutor/history"),

        // Gamification
        ("GET", "/api/v1/gamification/me"),
        ("GET", "/api/v1/gamification/points-history"),
        ("GET", "/api/v1/gamification/points"),
        ("GET", "/api/v1/gamification/badges"),
        ("GET", "/api/v1/gamification/leaderboard"),

        // Community
        ("GET", "/api/v1/community/posts"),
        ("POST", "/api/v1/community/posts"),
        ("GET", "/api/v1/community/posts/{id}"),
        ("POST", "/api/v1/community/posts/{id}/answers"),
        ("PATCH", "/api/v1/community/answers/{id}/best"),
        ("DELETE", "/api/v1/admin/community/posts/{id}"),
        ("DELETE", "/api/v1/community/answers/{id}"),

        // Parent
        ("POST", "/api/v1/parent/link"),
        ("GET", "/api/v1/parent/students"),
        ("GET", "/api/v1/parent/students/{id}/dashboard"),
        ("GET", "/api/v1/parent/students/{studentId}/progress"),

        // Admin
        ("GET", "/api/v1/admin/users"),
        ("PATCH", "/api/v1/admin/users/{id}/status"),
        ("POST", "/api/v1/admin/users/{id}/suspend"),
        ("POST", "/api/v1/admin/users/{id}/ban"),
        ("POST", "/api/v1/admin/users/{id}/reactivate"),
        ("POST", "/api/v1/admin/users/{id}/promote-reviewer"),
        ("POST", "/api/v1/admin/reviewers"),
        ("GET", "/api/v1/admin/content/{type}"),
        ("POST", "/api/v1/admin/content/{type}"),
        ("PUT", "/api/v1/admin/content/{type}/{id}"),
        ("POST", "/api/v1/admin/revisions/{id}/submit"),
        ("PUT", "/api/v1/admin/revisions/{id}"),
        ("DELETE", "/api/v1/admin/content/{type}/{id}"),
        ("POST", "/api/v1/admin/content/{type}/{id}/restore"),
        ("GET", "/api/v1/admin/audit-log"),
        ("POST", "/api/v1/admin/ai/generate-questions"),
        ("POST", "/api/v1/admin/ai/generate-summary"),

        // Review
        ("GET", "/api/v1/review/revisions"),
        ("GET", "/api/v1/review/revisions/{id}"),
        ("POST", "/api/v1/review/revisions/{id}/approve"),
        ("POST", "/api/v1/review/revisions/{id}/request-changes"),
        ("POST", "/api/v1/review/revisions/{id}/reject"),

        // Search
        ("GET", "/api/v1/search")
    ];

    [Fact]
    public async Task MatchesEndpointMatrix()
    {
        using var devFactory = _factory.WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using var client = devFactory.CreateClient();

        var liveResp = await client.GetAsync("/swagger/v1/swagger.json");
        liveResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var liveJson = await liveResp.Content.ReadAsStringAsync();

        var repoRoot = FindRepoRoot();
        var artifactPath = Path.Combine(repoRoot, "artifacts", "openapi.json");
        File.Exists(artifactPath).Should().BeTrue("committed artifacts/openapi.json must exist");
        var committedJson = await File.ReadAllTextAsync(artifactPath);

        // Enforce zero drift against the committed OpenAPI contract (normalizing CRLF vs LF).
        NormalizeNewlines(liveJson).Should().Be(
            NormalizeNewlines(committedJson),
            "artifacts/openapi.json must match the live /swagger/v1/swagger.json output with zero drift");

        using var doc = JsonDocument.Parse(liveJson);
        var paths = doc.RootElement.GetProperty("paths");

        var liveOperations = new HashSet<(string Method, string Path)>();
        foreach (var pathProp in paths.EnumerateObject())
        {
            foreach (var methodProp in pathProp.Value.EnumerateObject())
            {
                liveOperations.Add((methodProp.Name.ToUpperInvariant(), pathProp.Name));
            }
        }

        var expectedOperations = SpecEndpointMatrix.ToHashSet();
        liveOperations.Should().BeEquivalentTo(
            expectedOperations,
            "OpenAPI operations must match SpecEndpointMatrix exactly with neither missing nor undocumented operations");
    }

    [Fact]
    public async Task NoUndeclaredStatusCodes()
    {
        using var devFactory = _factory.WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using var anonClient = devFactory.CreateClient();

        var liveJson = await anonClient.GetStringAsync("/swagger/v1/swagger.json");
        using var doc = JsonDocument.Parse(liveJson);
        var paths = doc.RootElement.GetProperty("paths");

        // Seed minimal users/content so we can exercise real 200, 201, 204, 400, 401, 403, 404, 409 responses.
        var unique = Guid.NewGuid().ToString("N");
        var studentId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        Guid unitId;
        Guid lessonId;
        Guid exerciseId;
        Guid quizId;
        Guid expiredQuizAttemptId;
        Guid mockExamId;
        Guid submittedMockAttemptId;

        await using (var scope = devFactory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.Users.AddRange(
                new User { Id = studentId, Email = $"oa_stu_{unique}@codebac.test", FullName = "OA Student", Role = UserRole.Student, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
                new User { Id = adminId, Email = $"oa_adm_{unique}@codebac.test", FullName = "OA Admin", Role = UserRole.Admin, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
                new User { Id = reviewerId, Email = $"oa_rev_{unique}@codebac.test", FullName = "OA Reviewer", Role = UserRole.Reviewer, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow });
            db.StudentProfiles.Add(new StudentProfile { StudentId = studentId, TotalPoints = 0, LeaderboardOptIn = true, CreatedAt = DateTime.UtcNow });

            var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة عقد", TitleEn = $"OA Subject {unique}", CreatedAt = DateTime.UtcNow };
            var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة عقد", TitleEn = "OA Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس عقد", TitleEn = "OA Lesson", Content = "Body", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var exercise = new Exercise { Id = Guid.NewGuid(), LessonId = lesson.Id, Title = "OA Exercise", Description = "Desc", SolutionCode = "print(1)", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var quiz = new Quiz { Id = Guid.NewGuid(), LessonId = lesson.Id, Title = "OA Quiz", MaxAttempts = 3, ScorePolicy = "Highest", CreatedAt = DateTime.UtcNow };
            var expiredQuizAttempt = new QuizAttempt
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                QuizId = quiz.Id,
                AttemptNumber = 1,
                Status = QuizAttemptStatus.InProgress,
                StartedAt = DateTime.UtcNow.AddHours(-2),
                CreatedAt = DateTime.UtcNow.AddHours(-2)
            };
            var mockExam = new MockExam { Id = Guid.NewGuid(), SubjectId = subject.Id, Title = "OA Mock", DurationMinutes = 30, MaxAttempts = 3, ScorePolicy = "Highest", CreatedAt = DateTime.UtcNow };
            var submittedMockAttempt = new MockExamAttempt
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                ExamId = mockExam.Id,
                StartedAt = DateTime.UtcNow.AddMinutes(-10),
                SubmittedAt = DateTime.UtcNow.AddMinutes(-5),
                CreatedAt = DateTime.UtcNow.AddMinutes(-10)
            };

            db.Subjects.Add(subject);
            db.Units.Add(unit);
            db.Lessons.Add(lesson);
            db.Exercises.Add(exercise);
            db.Quizzes.Add(quiz);
            db.QuizAttempts.Add(expiredQuizAttempt);
            db.MockExams.Add(mockExam);
            db.MockExamAttempts.Add(submittedMockAttempt);
            await db.SaveChangesAsync();
            unitId = unit.Id;
            lessonId = lesson.Id;
            exerciseId = exercise.Id;
            quizId = quiz.Id;
            expiredQuizAttemptId = expiredQuizAttempt.Id;
            mockExamId = mockExam.Id;
            submittedMockAttemptId = submittedMockAttempt.Id;
        }

        using var studentClient = CreateAuthClient(devFactory, studentId, "student");
        using var adminClient = CreateAuthClient(devFactory, adminId, "admin");
        using var reviewerClient = CreateAuthClient(devFactory, reviewerId, "reviewer");

        // 200 OK
        AssertStatusDeclared(paths, "GET", "/health", await anonClient.GetAsync("/health"), HttpStatusCode.OK);
        AssertStatusDeclared(paths, "GET", "/api/v1/subjects", await studentClient.GetAsync("/api/v1/subjects"), HttpStatusCode.OK);
        AssertStatusDeclared(paths, "GET", "/api/v1/users/me", await studentClient.GetAsync("/api/v1/users/me"), HttpStatusCode.OK);
        AssertStatusDeclared(paths, "GET", "/api/v1/search", await studentClient.GetAsync("/api/v1/search?q=OA"), HttpStatusCode.OK);
        AssertStatusDeclared(paths, "GET", "/api/v1/code/languages", await studentClient.GetAsync("/api/v1/code/languages"), HttpStatusCode.OK);

        // 201 Created
        var regEmail = $"oa_reg_{unique}@codebac.test";
        var regResp = await anonClient.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "OA Registered",
            email = regEmail,
            password = "StrongPassword!1",
            confirmPassword = "StrongPassword!1"
        });
        AssertStatusDeclared(paths, "POST", "/api/v1/auth/register/student", regResp, HttpStatusCode.Created);

        var postResp = await studentClient.PostAsJsonAsync("/api/v1/community/posts", new
        {
            lessonId,
            title = "OA Contract Post",
            content = "Valid post body with more than ten characters."
        });
        AssertStatusDeclared(paths, "POST", "/api/v1/community/posts", postResp, HttpStatusCode.Created);

        var revCreateResp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson?draft=true", new
        {
            unitId,
            titleAr = "درس مسودة",
            titleEn = $"OA Draft {unique}",
            orderIndex = 2
        });
        AssertStatusDeclared(paths, "POST", "/api/v1/admin/content/{type}", revCreateResp, HttpStatusCode.Created);

        // 204 No Content
        AssertStatusDeclared(
            paths,
            "PUT",
            "/api/v1/users/profile",
            await studentClient.PutAsJsonAsync("/api/v1/users/profile", new { leaderboardOptIn = true }),
            HttpStatusCode.NoContent);
        AssertStatusDeclared(
            paths,
            "POST",
            "/api/v1/auth/logout",
            await anonClient.PostAsync("/api/v1/auth/logout", null),
            HttpStatusCode.NoContent);
        AssertStatusDeclared(
            paths,
            "DELETE",
            "/api/v1/admin/content/{type}/{id}",
            await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}"),
            HttpStatusCode.NoContent);
        AssertStatusDeclared(
            paths,
            "POST",
            "/api/v1/admin/content/{type}/{id}/restore",
            await adminClient.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null),
            HttpStatusCode.NoContent);

        // 400 Bad Request
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/glossary",
            await studentClient.GetAsync("/api/v1/glossary?page=0"),
            HttpStatusCode.BadRequest);
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/search",
            await studentClient.GetAsync("/api/v1/search?q="),
            HttpStatusCode.BadRequest);

        // 401 Unauthorized (invalid login credentials)
        AssertStatusDeclared(
            paths,
            "POST",
            "/api/v1/auth/login",
            await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@codebac.test", password = "WrongPassword!1" }),
            HttpStatusCode.Unauthorized);

        // 403 Forbidden (role checks + locked exercise solution)
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/admin/users",
            await studentClient.GetAsync("/api/v1/admin/users"),
            HttpStatusCode.Forbidden);
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/review/revisions",
            await studentClient.GetAsync("/api/v1/review/revisions"),
            HttpStatusCode.Forbidden);
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/exercises/{id}/solution",
            await studentClient.GetAsync($"/api/v1/exercises/{exerciseId}/solution"),
            HttpStatusCode.Forbidden);

        // 404 Not Found (route-parameter and body-referenced entity lookups)
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/lessons/{id}",
            await studentClient.GetAsync($"/api/v1/lessons/{Guid.NewGuid()}"),
            HttpStatusCode.NotFound);
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/review/revisions/{id}",
            await reviewerClient.GetAsync($"/api/v1/review/revisions/{Guid.NewGuid()}"),
            HttpStatusCode.NotFound);
        AssertStatusDeclared(
            paths,
            "POST",
            "/api/v1/community/posts",
            await studentClient.PostAsJsonAsync("/api/v1/community/posts", new
            {
                lessonId = Guid.NewGuid(),
                title = "Missing Lesson Post",
                content = "Valid post body with more than ten characters."
            }),
            HttpStatusCode.NotFound);
        AssertStatusDeclared(
            paths,
            "POST",
            "/api/v1/ai/tutor",
            await studentClient.PostAsJsonAsync("/api/v1/ai/tutor", new
            {
                query = "Help me with this lesson",
                lessonId = Guid.NewGuid()
            }),
            HttpStatusCode.NotFound);
        AssertStatusDeclared(
            paths,
            "POST",
            "/api/v1/admin/ai/generate-questions",
            await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-questions", new
            {
                lessonId = Guid.NewGuid(),
                count = 1
            }),
            HttpStatusCode.NotFound);

        // 409 Conflict (duplicate registration + expired/submitted attempt GETs)
        var dupRegResp = await anonClient.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "OA Duplicate",
            email = regEmail,
            password = "StrongPassword!1",
            confirmPassword = "StrongPassword!1"
        });
        AssertStatusDeclared(paths, "POST", "/api/v1/auth/register/student", dupRegResp, HttpStatusCode.Conflict);
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/quizzes/{id}/attempts/{attemptId}",
            await studentClient.GetAsync($"/api/v1/quizzes/{quizId}/attempts/{expiredQuizAttemptId}"),
            HttpStatusCode.Conflict);
        AssertStatusDeclared(
            paths,
            "GET",
            "/api/v1/mock-exams/{id}/attempts/{attemptId}",
            await studentClient.GetAsync($"/api/v1/mock-exams/{mockExamId}/attempts/{submittedMockAttemptId}"),
            HttpStatusCode.Conflict);

        // Verify 429 and 503 declarations on rate-limited and downstream-dependency endpoints
        foreach (var (method, path) in new[]
        {
            ("POST", "/api/v1/auth/login"),
            ("POST", "/api/v1/ai/tutor"),
            ("POST", "/api/v1/code/run"),
            ("POST", "/api/v1/community/posts")
        })
        {
            paths.GetProperty(path).GetProperty(method.ToLowerInvariant())
                .GetProperty("responses").TryGetProperty("429", out _)
                .Should().BeTrue($"{method} {path} must declare 429 Too Many Requests");
        }

        foreach (var (method, path) in new[]
        {
            ("POST", "/api/v1/code/run"),
            ("POST", "/api/v1/exercises/{id}/submit"),
            ("POST", "/api/v1/ai/tutor"),
            ("POST", "/api/v1/admin/ai/generate-questions"),
            ("POST", "/api/v1/admin/ai/generate-summary")
        })
        {
            paths.GetProperty(path).GetProperty(method.ToLowerInvariant())
                .GetProperty("responses").TryGetProperty("503", out _)
                .Should().BeTrue($"{method} {path} must declare 503 Service Unavailable");
        }

        // Verify all non-2xx declared responses use application/problem+json
        foreach (var pathProp in paths.EnumerateObject())
        {
            foreach (var methodProp in pathProp.Value.EnumerateObject())
            {
                if (!methodProp.Value.TryGetProperty("responses", out var responses))
                {
                    continue;
                }

                foreach (var respProp in responses.EnumerateObject())
                {
                    if (int.TryParse(respProp.Name, out var code) && code >= 400)
                    {
                        respProp.Value.TryGetProperty("content", out var content).Should().BeTrue(
                            $"{methodProp.Name.ToUpperInvariant()} {pathProp.Name} status {code} must declare content");
                        content.TryGetProperty("application/problem+json", out _).Should().BeTrue(
                            $"{methodProp.Name.ToUpperInvariant()} {pathProp.Name} status {code} must use application/problem+json");
                    }
                }
            }
        }
    }

    private static void AssertStatusDeclared(
        JsonElement paths,
        string method,
        string pathTemplate,
        HttpResponseMessage response,
        HttpStatusCode expectedStatus)
    {
        response.StatusCode.Should().Be(expectedStatus, $"{method} {pathTemplate} expected {(int)expectedStatus}");
        var statusKey = ((int)response.StatusCode).ToString();

        paths.TryGetProperty(pathTemplate, out var pathItem).Should().BeTrue($"OpenAPI must declare path {pathTemplate}");
        pathItem.TryGetProperty(method.ToLowerInvariant(), out var op).Should().BeTrue($"OpenAPI must declare {method} {pathTemplate}");
        op.GetProperty("responses").TryGetProperty(statusKey, out _).Should().BeTrue(
            $"OpenAPI operation {method} {pathTemplate} must explicitly declare status code {statusKey}");
    }

    private static HttpClient CreateAuthClient(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        Guid userId,
        string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static string NormalizeNewlines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CodeBac.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root (CodeBac.slnx).");
    }
}

