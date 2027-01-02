using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace CodeBac.IntegrationTests;

public class LoadProfileTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly ITestOutputHelper _output;

    public LoadProfileTests(TestWebApplicationFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    [Fact]
    public async Task PerformanceIndexes_ExistInPostgreSql()
    {
        var expectedIndexes = new[]
        {
            "IX_CONTENT_REVISIONS_status_created_at",
            "IX_CONTENT_REVISIONS_type_entity_rev",
            "IX_AUDIT_LOGS_created_at",
            "IX_AUDIT_LOGS_action_created_at",
            "IX_AUDIT_LOGS_user_created_at",
            "IX_LEARNING_RECOMMENDATIONS_student_created",
            "IX_POINTS_TRANSACTIONS_student_created",
            "IX_POINTS_TRANSACTIONS_created_student",
            "IX_STUDENT_PROFILES_leaderboard",
            "IX_AI_INTERACTIONS_student_lesson_created",
            "IX_COMMUNITY_POSTS_created_at",
            "IX_COMMUNITY_POSTS_lesson_created"
        };

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var actualIndexes = await db.Database
            .SqlQueryRaw<string>("SELECT indexname FROM pg_indexes WHERE schemaname = 'public'")
            .ToListAsync();

        var indexSet = actualIndexes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var expected in expectedIndexes)
        {
            indexSet.Should().Contain(expected,
                "every Phase C/E list and filter path must be backed by a PostgreSQL index");
        }
    }

    [Fact]
    public async Task ReadAndTransactionalLatency_MeetsNfrTargets()
    {
        var (studentId, parentId, adminId, reviewerId, subjectId, lessonId, quizId, questionId, correctOptionId) =
            await SeedPerformanceDatasetAsync();

        await using var loadFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:GlobalPermitLimit"] = "10000",
                ["RateLimiting:ReadHeavyPermitLimit"] = "10000"
            })));

        using var studentClient = CreateLoadClient(loadFactory, studentId, "student");
        using var parentClient = CreateLoadClient(loadFactory, parentId, "parent");
        using var adminClient = CreateLoadClient(loadFactory, adminId, "admin");
        using var reviewerClient = CreateLoadClient(loadFactory, reviewerId, "reviewer");

        const int readSamples = 20;
        var simpleReadEndpoints = new (string Name, HttpClient Client, string Url)[]
        {
            ("GET /subjects", studentClient, "/api/v1/subjects"),
            ("GET /subjects/{id}/units", studentClient, $"/api/v1/subjects/{subjectId}/units"),
            ("GET /glossary", studentClient, "/api/v1/glossary?page=1&pageSize=20"),
            ("GET /search", studentClient, "/api/v1/search?q=Python"),
            ("GET /recommendations", studentClient, "/api/v1/recommendations"),
            ("GET /quizzes", studentClient, "/api/v1/quizzes?page=1&pageSize=20"),
            ("GET /gamification/points-history", studentClient, "/api/v1/gamification/points-history?page=1&pageSize=20"),
            ("GET /gamification/leaderboard?type=alltime", studentClient, "/api/v1/gamification/leaderboard?type=alltime"),
            ("GET /gamification/leaderboard?type=weekly", studentClient, "/api/v1/gamification/leaderboard?type=weekly"),
            ("GET /community/posts", studentClient, "/api/v1/community/posts?page=1&pageSize=20"),
            ("GET /ai/tutor/history", studentClient, "/api/v1/ai/tutor/history?page=1&pageSize=20"),
            ("GET /parent/students", parentClient, "/api/v1/parent/students"),
            ("GET /admin/users", adminClient, "/api/v1/admin/users?page=1&pageSize=20"),
            ("GET /admin/audit-log", adminClient, "/api/v1/admin/audit-log?page=1&pageSize=20&action=f5_perf_seed"),
            ("GET /admin/content/lesson", adminClient, "/api/v1/admin/content/lesson?page=1&pageSize=20"),
            ("GET /review/revisions", reviewerClient, "/api/v1/review/revisions"),
        };

        var aggregateReadEndpoints = new (string Name, HttpClient Client, string Url)[]
        {
            ("GET /users/me/dashboard", studentClient, "/api/v1/users/me/dashboard"),
            ("GET /progress/overview", studentClient, "/api/v1/progress/overview"),
            ("GET /gamification/me", studentClient, "/api/v1/gamification/me"),
            ("GET /parent/students/{id}/dashboard", parentClient, $"/api/v1/parent/students/{studentId}/dashboard"),
            ("GET /parent/students/{id}/progress", parentClient, $"/api/v1/parent/students/{studentId}/progress"),
        };

        // Warm up JIT, EF query plan cache, and Npgsql pool on every measured read endpoint.
        foreach (var (name, client, url) in simpleReadEndpoints.Concat(aggregateReadEndpoints))
        {
            var warmResp = await client.GetAsync(url);
            warmResp.StatusCode.Should().Be(HttpStatusCode.OK, $"warmup for {name} must succeed");
            if (name == "GET /admin/audit-log")
            {
                var body = await warmResp.Content.ReadAsStringAsync();
                body.Should().Contain("F5_PERF_SEED", "case-insensitive action filter must return the seeded uppercase row");
            }
        }

        foreach (var (name, client, url) in simpleReadEndpoints)
        {
            var timings = await MeasureAsync(readSamples, async () =>
            {
                var r = await client.GetAsync(url);
                r.StatusCode.Should().Be(HttpStatusCode.OK, $"endpoint {name} must succeed");
            });

            var p50 = Percentile(timings, 0.50);
            var p95 = Percentile(timings, 0.95);
            _output.WriteLine($"[F5 READ] {name}: P50={p50:F1} ms, P95={p95:F1} ms (target < 150 ms)");
            p95.Should().BeLessThan(150.0, $"{name} read P95 must meet the 150 ms §NFR target");
        }

        foreach (var (name, client, url) in aggregateReadEndpoints)
        {
            var timings = await MeasureAsync(readSamples, async () =>
            {
                var r = await client.GetAsync(url);
                r.StatusCode.Should().Be(HttpStatusCode.OK, $"endpoint {name} must succeed");
            });

            var p50 = Percentile(timings, 0.50);
            var p95 = Percentile(timings, 0.95);
            _output.WriteLine($"[F5 AGGREGATE] {name}: P50={p50:F1} ms, P95={p95:F1} ms (target < 400 ms)");
            p95.Should().BeLessThan(400.0, $"{name} aggregate read P95 must meet the 400 ms §NFR target");
        }

        // Warm up transactional write paths before recording percentiles.
        // Toggle leaderboardOptIn on every call so EF Core emits a real SQL UPDATE and index write.
        var nextOptIn = false;
        (await studentClient.PutAsJsonAsync(
            "/api/v1/users/profile",
            new { leaderboardOptIn = nextOptIn })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await studentClient.PatchAsJsonAsync(
            $"/api/v1/lessons/{lessonId}/progress",
            new { status = "InProgress" })).StatusCode.Should().Be(HttpStatusCode.OK);
        {
            var warmStart = await studentClient.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
            warmStart.StatusCode.Should().Be(HttpStatusCode.OK);
            var warmStarted = await warmStart.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
            (await studentClient.PutAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{warmStarted!.AttemptId}/answers",
                new { answers = new[] { new { questionId, selectedOptionId = correctOptionId } } }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            (await studentClient.PostAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{warmStarted.AttemptId}/submit",
                new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)])))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Transactional write paths: profile update + lesson progress update + quiz start/save/submit
        var profileWriteTimings = await MeasureAsync(10, async () =>
        {
            nextOptIn = !nextOptIn;
            var r = await studentClient.PutAsJsonAsync(
                "/api/v1/users/profile",
                new { leaderboardOptIn = nextOptIn });
            r.StatusCode.Should().Be(HttpStatusCode.NoContent);
        });
        if (!nextOptIn)
        {
            (await studentClient.PutAsJsonAsync(
                "/api/v1/users/profile",
                new { leaderboardOptIn = true })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        var profileP50 = Percentile(profileWriteTimings, 0.50);
        var profileP95 = Percentile(profileWriteTimings, 0.95);
        _output.WriteLine($"[F5 TX] PUT /users/profile: P50={profileP50:F1} ms, P95={profileP95:F1} ms (target < 400 ms)");
        profileP95.Should().BeLessThan(400.0, "transactional profile update P95 must be < 400 ms");

        var progressWriteTimings = await MeasureAsync(10, async () =>
        {
            var r = await studentClient.PatchAsJsonAsync(
                $"/api/v1/lessons/{lessonId}/progress",
                new { status = "InProgress" });
            r.StatusCode.Should().Be(HttpStatusCode.OK);
        });
        var progressP50 = Percentile(progressWriteTimings, 0.50);
        var progressP95 = Percentile(progressWriteTimings, 0.95);
        _output.WriteLine($"[F5 TX] PATCH /lessons/{{id}}/progress: P50={progressP50:F1} ms, P95={progressP95:F1} ms (target < 400 ms)");
        progressP95.Should().BeLessThan(400.0, "transactional lesson progress update P95 must be < 400 ms");

        var quizStartTimings = new List<double>();
        var quizSaveTimings = new List<double>();
        var quizSubmitTimings = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            var startResp = await studentClient.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
            startResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var started = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
            sw.Stop();
            quizStartTimings.Add(sw.Elapsed.TotalMilliseconds);

            sw.Restart();
            var saveResp = await studentClient.PutAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{started!.AttemptId}/answers",
                new { answers = new[] { new { questionId, selectedOptionId = correctOptionId } } });
            saveResp.StatusCode.Should().Be(HttpStatusCode.OK);
            sw.Stop();
            quizSaveTimings.Add(sw.Elapsed.TotalMilliseconds);

            sw.Restart();
            var submitResp = await studentClient.PostAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{started.AttemptId}/submit",
                new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]));
            submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
            sw.Stop();
            quizSubmitTimings.Add(sw.Elapsed.TotalMilliseconds);
        }

        var startP50 = Percentile(quizStartTimings, 0.50);
        var startP95 = Percentile(quizStartTimings, 0.95);
        _output.WriteLine($"[F5 TX] POST /quizzes/{{id}}/attempts: P50={startP50:F1} ms, P95={startP95:F1} ms (target < 400 ms)");
        startP95.Should().BeLessThan(400.0, "transactional quiz start P95 must meet §NFR target");

        var saveP50 = Percentile(quizSaveTimings, 0.50);
        var saveP95 = Percentile(quizSaveTimings, 0.95);
        _output.WriteLine($"[F5 TX] PUT /quizzes/{{id}}/attempts/{{attemptId}}/answers: P50={saveP50:F1} ms, P95={saveP95:F1} ms (target < 400 ms)");
        saveP95.Should().BeLessThan(400.0, "transactional quiz answer save P95 must meet §NFR target");

        var submitP50 = Percentile(quizSubmitTimings, 0.50);
        var submitP95 = Percentile(quizSubmitTimings, 0.95);
        _output.WriteLine($"[F5 TX] POST /quizzes/{{id}}/attempts/{{attemptId}}/submit: P50={submitP50:F1} ms, P95={submitP95:F1} ms (target < 400 ms)");
        submitP95.Should().BeLessThan(400.0, "transactional quiz submit P95 must meet §NFR target");
    }

    [Fact]
    public void LoadProfileScripts_CoverNewEndpoints()
    {
        var repoRoot = FindRepoRoot();
        var loadDir = Path.Combine(repoRoot, "tests", "load");
        var ciPath = Path.Combine(repoRoot, ".github", "workflows", "ci.yml");

        var browse = File.ReadAllText(Path.Combine(loadDir, "browse.js"));
        var dashboard = File.ReadAllText(Path.Combine(loadDir, "dashboard.js"));
        var studentFlow = File.ReadAllText(Path.Combine(loadDir, "student_flow.js"));
        var parentFlowPath = Path.Combine(loadDir, "parent_flow.js");
        var adminFlowPath = Path.Combine(loadDir, "admin_flow.js");
        var results = File.ReadAllText(Path.Combine(loadDir, "RESULTS.md"));
        var ciYaml = File.ReadAllText(ciPath);

        File.Exists(parentFlowPath).Should().BeTrue("parent journey k6 script must exist");
        File.Exists(adminFlowPath).Should().BeTrue("admin/reviewer journey k6 script must exist");

        var parentFlow = File.ReadAllText(parentFlowPath);
        var adminFlow = File.ReadAllText(adminFlowPath);

        browse.Should().Contain("/api/v1/subjects").And.Contain("/api/v1/glossary");
        dashboard.Should().Contain("/api/v1/users/me/dashboard");

        studentFlow.Should().Contain("/api/v1/search");
        studentFlow.Should().Contain("/api/v1/progress/overview");
        studentFlow.Should().Contain("/api/v1/gamification/me");
        studentFlow.Should().Contain("/api/v1/gamification/points-history");
        studentFlow.Should().Contain("/api/v1/gamification/leaderboard");
        studentFlow.Should().Contain("/api/v1/recommendations");
        studentFlow.Should().Contain("/api/v1/quizzes");
        studentFlow.Should().Contain("/api/v1/ai/tutor/history");
        studentFlow.Should().Contain("/api/v1/community/posts");
        studentFlow.Should().Contain("/api/v1/users/profile");
        studentFlow.Should().Contain("p(95)<150");
        studentFlow.Should().Contain("p(95)<400");

        parentFlow.Should().Contain("/api/v1/parent/students");
        parentFlow.Should().Contain("/dashboard");
        parentFlow.Should().Contain("/progress");
        parentFlow.Should().Contain("p(95)<150");
        parentFlow.Should().Contain("p(95)<400");

        adminFlow.Should().Contain("/api/v1/admin/users");
        adminFlow.Should().Contain("/api/v1/admin/audit-log");
        adminFlow.Should().Contain("/api/v1/admin/content/");
        adminFlow.Should().Contain("/api/v1/review/revisions");
        adminFlow.Should().Contain("p(95)<150");

        results.Should().Contain("F5");
        results.Should().Contain("G5");
        results.Should().Contain("student_flow.js");
        results.Should().Contain("parent_flow.js");
        results.Should().Contain("admin_flow.js");
        results.Should().Contain("GET /api/v1/parent/students");
        results.Should().Contain("GET /api/v1/admin/users");

        ciYaml.Should().Contain("tests/load/RESULTS.md");
        ciYaml.Should().Contain("tests/load/*.js");
        ciYaml.Should().Contain("coverage.cobertura.xml");
    }

    private static async Task<List<double>> MeasureAsync(int count, Func<Task> action)
    {
        var samples = new List<double>(count);
        for (var i = 0; i < count; i++)
        {
            var sw = Stopwatch.StartNew();
            await action();
            sw.Stop();
            samples.Add(sw.Elapsed.TotalMilliseconds);
        }
        return samples;
    }

    private static double Percentile(List<double> values, double percentile)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var idx = Math.Clamp((int)Math.Ceiling(percentile * sorted.Count) - 1, 0, sorted.Count - 1);
        return sorted[idx];
    }

    private async Task<(Guid StudentId, Guid ParentId, Guid AdminId, Guid ReviewerId, Guid SubjectId, Guid LessonId, Guid QuizId, Guid QuestionId, Guid CorrectOptionId)>
        SeedPerformanceDatasetAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        db.Users.AddRange(
            new User { Id = studentId, Email = $"f5_stu_{studentId:N}@codebac.test", FullName = "F5 Student", Role = UserRole.Student, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = parentId, Email = $"g5_par_{parentId:N}@codebac.test", FullName = "G5 Parent", Role = UserRole.Parent, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = adminId, Email = $"f5_adm_{adminId:N}@codebac.test", FullName = "F5 Admin", Role = UserRole.Admin, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = reviewerId, Email = $"f5_rev_{reviewerId:N}@codebac.test", FullName = "F5 Reviewer", Role = UserRole.Reviewer, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow });
        db.StudentProfiles.Add(new StudentProfile { StudentId = studentId, TotalPoints = 50, LeaderboardOptIn = true, CreatedAt = DateTime.UtcNow });
        db.Streaks.Add(new Streak { Id = Guid.NewGuid(), StudentId = studentId, CurrentStreak = 3, LongestStreak = 5, LastLoginDate = DateOnly.FromDateTime(DateTime.UtcNow), CreatedAt = DateTime.UtcNow });
        db.ParentStudentRelationships.Add(new ParentStudentRelationship { Id = Guid.NewGuid(), ParentId = parentId, StudentId = studentId, CreatedAt = DateTime.UtcNow });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة F5", TitleEn = $"Python F5 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة F5", TitleEn = "Python F5 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس بايثون F5", TitleEn = "Python F5 Lesson", Content = "Python loops and variables", OrderIndex = 1, CreatedAt = DateTime.UtcNow };

        var question = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "What is Python?", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };
        var optRight = new AnswerOption { Id = Guid.NewGuid(), QuestionId = question.Id, OptionText = "A programming language", IsCorrect = true, CreatedAt = DateTime.UtcNow };
        var optWrong = new AnswerOption { Id = Guid.NewGuid(), QuestionId = question.Id, OptionText = "A spreadsheet", IsCorrect = false, CreatedAt = DateTime.UtcNow };
        question.Options.Add(optRight);
        question.Options.Add(optWrong);

        var quiz = new Quiz { Id = Guid.NewGuid(), LessonId = lesson.Id, Title = "F5 Quiz", MaxAttempts = 10, ScorePolicy = "Highest", CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Questions.Add(question);
        db.Quizzes.Add(quiz);
        db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = question.Id, OrderIndex = 1 });
        db.GlossaryTerms.Add(new GlossaryTerm { Id = Guid.NewGuid(), TermAr = "متغير", TermArNormalized = "متغير", TermEn = "Python Variable", DefinitionAr = "تخزين قيمة", DefinitionArNormalized = "تخزين قيمة", DefinitionEn = "Stores a value in Python", CreatedAt = DateTime.UtcNow });
        db.LearningRecommendations.Add(new LearningRecommendation { Id = Guid.NewGuid(), StudentId = studentId, LessonId = lesson.Id, Reason = "F5 test recommendation", CreatedAt = DateTime.UtcNow });
        db.PointsTransactions.Add(new PointsTransaction { Id = Guid.NewGuid(), StudentId = studentId, Points = 50, Reason = $"f5_seed:{studentId:N}", CreatedAt = DateTime.UtcNow });
        db.AiInteractions.Add(new AiInteraction { Id = Guid.NewGuid(), StudentId = studentId, LessonId = lesson.Id, Prompt = "What is Python?", Response = "Python is a language.", CreatedAt = DateTime.UtcNow });
        db.CommunityPosts.Add(new CommunityPost { Id = Guid.NewGuid(), UserId = studentId, LessonId = lesson.Id, Title = "F5 Community Post", Content = "How do Python loops work?", CreatedAt = DateTime.UtcNow });
        db.ContentRevisions.Add(new ContentRevision { Id = Guid.NewGuid(), EntityType = "lesson", EntityId = lesson.Id, RevisionNumber = 1, ContentSnapshot = "{\"title\":\"F5\"}", Status = RevisionStatus.PendingReview, AuthorId = adminId, CreatedAt = DateTime.UtcNow });
        db.AuditLogs.Add(new AuditLog { Id = Guid.NewGuid(), UserId = adminId, Action = "F5_PERF_SEED", Details = "{}", CreatedAt = DateTime.UtcNow });

        await db.SaveChangesAsync();
        return (studentId, parentId, adminId, reviewerId, subject.Id, lesson.Id, quiz.Id, question.Id, optRight.Id);
    }

    private static HttpClient CreateLoadClient(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        Guid userId,
        string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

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

