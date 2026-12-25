using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Admin;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Review;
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

public class QuestionGenerationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public QuestionGenerationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CreatesDraftsOnly()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");

        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-questions",
            new GenerateQuestionsRequest(lessonId, 2, "Easy"),
            TestJson.Options);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<GeneratedQuestionsResponse>(TestJson.Options);
        result.Should().NotBeNull();
        result!.LessonId.Should().Be(lessonId);
        result.RequestedCount.Should().Be(2);
        result.RevisionsCreated.Should().Be(2);
        result.RevisionIds.Should().HaveCount(2);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var revisions = await db.ContentRevisions
            .AsNoTracking()
            .Where(r => result.RevisionIds.Contains(r.Id))
            .ToListAsync();

        revisions.Should().HaveCount(2);
        revisions.Should().OnlyContain(r =>
            r.EntityType == "question" &&
            r.EntityId == null &&
            r.Status == RevisionStatus.PendingReview &&
            r.AuthorId == adminId);
    }

    [Fact]
    public async Task NoLiveQuestionBeforeApproval()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");

        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-questions",
            new GenerateQuestionsRequest(lessonId, 2, "Easy"),
            TestJson.Options);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var generated = await resp.Content.ReadFromJsonAsync<GeneratedQuestionsResponse>(TestJson.Options);
        generated!.RevisionsCreated.Should().Be(2);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var liveQuestions = await db.Questions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(q => q.LessonId == lessonId)
            .ToListAsync();

        liveQuestions.Should().BeEmpty("AI-generated questions must never be published directly before reviewer approval");
    }

    [Fact]
    public async Task ApprovalCreatesQuestionAndOptions()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, reviewerId, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");
        var reviewerClient = CreateClient(app, reviewerId, "reviewer");

        var genResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-questions",
            new GenerateQuestionsRequest(lessonId, 1, "Easy"),
            TestJson.Options);
        genResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var generated = await genResp.Content.ReadFromJsonAsync<GeneratedQuestionsResponse>(TestJson.Options);
        generated!.RevisionsCreated.Should().Be(1);
        var revisionId = generated.RevisionIds.Single();

        // Reviewer approves through E11 pipeline
        var approveResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{revisionId}/approve",
            new ApproveRevisionRequest("Looks accurate and curriculum-aligned."));
        approveResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Repeat approval rejected with 409 (no duplicate entity)
        var secondApprove = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{revisionId}/approve",
            new ApproveRevisionRequest("Duplicate attempt"));
        secondApprove.StatusCode.Should().Be(HttpStatusCode.Conflict);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var revision = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId);
        revision.Status.Should().Be(RevisionStatus.Approved);
        revision.EntityId.Should().NotBeNull();

        var liveQuestions = await db.Questions
            .AsNoTracking()
            .Include(q => q.Options)
            .Where(q => q.LessonId == lessonId)
            .ToListAsync();

        var created = liveQuestions.Should().ContainSingle().Subject;
        created.Id.Should().Be(revision.EntityId!.Value);
        created.QuestionText.Should().Be("What is the output of print(2 ** 3)?");
        created.Difficulty.Should().Be("Easy");
        created.Options.Should().HaveCount(3);
        created.Options.Should().ContainSingle(o => o.IsCorrect && o.OptionText == "8");

        var reindexRow = await db.ContentReindexQueue
            .AsNoTracking()
            .SingleOrDefaultAsync(q => q.RevisionId == revisionId);
        reindexRow.Should().NotBeNull();
        reindexRow!.EntityType.Should().Be("question");
        reindexRow.EntityId.Should().Be(created.Id);
    }

    [Fact]
    public async Task InvalidPayload_IsRejected()
    {
        // 1. HTTP AI payload with invalid question (only 1 option + out-of-range correctIndex) -> rejected, zero rows
        var badOptionsHandler = new FakeAiHandler
        {
            RawGenerateQuestionsResponseOverride = """
                {
                  "questions": [
                    {
                      "questionText": "Broken question?",
                      "difficulty": "Easy",
                      "options": ["Only one"],
                      "correctIndex": 5,
                      "explanation": "Invalid"
                    }
                  ]
                }
                """
        };
        await using (var app = CreateFactoryWithFakeAi(badOptionsHandler))
        {
            var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                new GenerateQuestionsRequest(lessonId, 1, "Easy"),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().BeOneOf(
                ErrorCodes.InvalidSnapshot, ErrorCodes.ValidationError);

            await AssertNoRevisionsOrQuestionsForLessonAsync(app, lessonId);
        }

        // 2. HTTP AI payload omitting correctIndex -> rejected (never silently defaults to 0)
        var missingCorrectIndexHandler = new FakeAiHandler
        {
            RawGenerateQuestionsResponseOverride = """
                {
                  "questions": [
                    {
                      "questionText": "Which option is right?",
                      "difficulty": "Easy",
                      "options": ["Option A", "Option B"],
                      "explanation": "Missing correctIndex"
                    }
                  ]
                }
                """
        };
        await using (var app = CreateFactoryWithFakeAi(missingCorrectIndexHandler))
        {
            var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                new GenerateQuestionsRequest(lessonId, 1, "Easy"),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.InvalidSnapshot);

            await AssertNoRevisionsOrQuestionsForLessonAsync(app, lessonId);
        }

        // 3. HTTP AI payload with empty questions array or mixed valid + invalid batch -> rejected atomically
        var mixedBatchHandler = new FakeAiHandler
        {
            RawGenerateQuestionsResponseOverride = """
                {
                  "questions": [
                    {
                      "questionText": "Valid first question?",
                      "difficulty": "Easy",
                      "options": ["A", "B"],
                      "correctIndex": 0
                    },
                    {
                      "questionText": "Second question missing options",
                      "difficulty": "Easy",
                      "options": ["Only one"],
                      "correctIndex": 0
                    }
                  ]
                }
                """
        };
        await using (var app = CreateFactoryWithFakeAi(mixedBatchHandler))
        {
            var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                new GenerateQuestionsRequest(lessonId, 2, "Easy"),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.InvalidSnapshot);

            await AssertNoRevisionsOrQuestionsForLessonAsync(app, lessonId);
        }

        // 4. HTTP AI payload with empty questions array -> rejected
        var emptyQuestionsHandler = new FakeAiHandler
        {
            RawGenerateQuestionsResponseOverride = """{ "questions": [] }"""
        };
        await using (var app = CreateFactoryWithFakeAi(emptyQuestionsHandler))
        {
            var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                new GenerateQuestionsRequest(lessonId, 1, "Easy"),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.InvalidSnapshot);

            await AssertNoRevisionsOrQuestionsForLessonAsync(app, lessonId);
        }

        // 5. HTTP AI payload with malformed/non-JSON body -> 503 AI_UNAVAILABLE, zero rows
        var malformedJsonHandler = new FakeAiHandler
        {
            RawGenerateQuestionsResponseOverride = "{not valid json"
        };
        await using (var app = CreateFactoryWithFakeAi(malformedJsonHandler))
        {
            var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                new GenerateQuestionsRequest(lessonId, 1, "Easy"),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AiUnavailable);

            await AssertNoRevisionsOrQuestionsForLessonAsync(app, lessonId);
        }

        // 3. In-process AI returning mixed valid + invalid question -> entire batch rejected atomically (0 revisions)
        var badInProcessAi = new FakeAiService
        {
            GeneratedQuestionsOverride =
            [
                new GeneratedQuestionDto("Valid question?", "Easy", ["A", "B"], 0, "ok"),
                new GeneratedQuestionDto("   ", "Easy", ["A", "B"], 99, "bad")
            ]
        };
        await using (var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAiService>();
                services.AddSingleton<IAiService>(badInProcessAi);
            });
        }))
        {
            var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                new GenerateQuestionsRequest(lessonId, 2, "Easy"),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            await AssertNoRevisionsOrQuestionsForLessonAsync(app, lessonId);
        }
    }

    [Fact]
    public async Task SendsLessonContext_SupportsTrueFalse_AndHandlesPartialCount()
    {
        var fakeHandler = new FakeAiHandler
        {
            RawGenerateQuestionsResponseOverride = """
                {
                  "questions": [
                    {
                      "questionText": "ما ناتج print(2 ** 3)؟",
                      "questionType": "mcq",
                      "difficulty": "Medium",
                      "options": ["6", "8", "9", "4"],
                      "correctIndex": 1,
                      "explanation": "المعامل ** يرفع للأس."
                    },
                    {
                      "questionText": "المعامل ** يستخدم لحساب الأس في بايثون.",
                      "questionType": "true_false",
                      "difficulty": "Easy",
                      "options": ["صح", "خطأ"],
                      "correctIndex": 0,
                      "explanation": "نعم، ** هو معامل الأس في بايثون."
                    }
                  ]
                }
                """
        };
        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var (adminId, reviewerId, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");
        var reviewerClient = CreateClient(app, reviewerId, "reviewer");

        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-questions",
            new GenerateQuestionsRequest(lessonId, Count: 1, Difficulty: "Medium", McqCount: 2, TrueFalseCount: 2),
            TestJson.Options);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<GeneratedQuestionsResponse>(TestJson.Options);
        result.Should().NotBeNull();
        result!.RequestedCount.Should().Be(4);
        result.RevisionsCreated.Should().Be(2);
        result.RevisionIds.Should().HaveCount(2);

        var outbound = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/internal/generate-questions").Subject;
        using (var reqDoc = JsonDocument.Parse(outbound.Body!))
        {
            reqDoc.RootElement.GetProperty("count").GetInt32().Should().Be(4);
            reqDoc.RootElement.GetProperty("mcqCount").GetInt32().Should().Be(2);
            reqDoc.RootElement.GetProperty("trueFalseCount").GetInt32().Should().Be(2);
            reqDoc.RootElement.GetProperty("context").GetString().Should().Contain("exponentiation");
        }

        // Approve the TrueFalse revision and confirm live entity has QuestionType == "TrueFalse" and 2 options
        var tfRevisionId = result.RevisionIds[1];
        (await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{tfRevisionId}/approve",
            new ApproveRevisionRequest("Approved True/False item."))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var liveTf = await db.Questions.AsNoTracking().Include(q => q.Options)
            .SingleAsync(q => q.LessonId == lessonId && q.QuestionType == "TrueFalse");
        liveTf.Options.Should().HaveCount(2);
        liveTf.Options.Should().ContainSingle(o => o.IsCorrect && o.OptionText == "صح");
    }

    [Fact]
    public async Task LessonWithInsufficientContent_Returns400()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var lesson = await db.Lessons.SingleAsync(l => l.Id == lessonId);
            lesson.Content = "Too short";
            await db.SaveChangesAsync();
        }

        var adminClient = CreateClient(app, adminId, "admin");
        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-questions",
            new GenerateQuestionsRequest(lessonId, 2, "Easy"),
            TestJson.Options);

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        fakeHandler.CapturedRequests.Should().BeEmpty("AI must not be called when lesson content is insufficient");
    }

    [Fact]
    public async Task InvalidSplitCounts_Returns400()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);
        var (adminId, _, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");

        foreach (var badRequest in new[]
        {
            new GenerateQuestionsRequest(lessonId, McqCount: -1, TrueFalseCount: 2),
            new GenerateQuestionsRequest(lessonId, McqCount: 2, TrueFalseCount: -1),
            new GenerateQuestionsRequest(lessonId, McqCount: 0, TrueFalseCount: 0),
            new GenerateQuestionsRequest(lessonId, McqCount: 15, TrueFalseCount: 6)
        })
        {
            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-questions",
                badRequest,
                TestJson.Options);
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        fakeHandler.CapturedRequests.Should().BeEmpty();
    }

    private static async Task AssertNoRevisionsOrQuestionsForLessonAsync(
        WebApplicationFactory<Program> app,
        Guid lessonId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var lessonToken = lessonId.ToString();
        (await db.ContentRevisions.AsNoTracking()
            .AnyAsync(r => r.ContentSnapshot.Contains(lessonToken)))
            .Should().BeFalse("rejected AI payload must not persist partial revisions");

        (await db.Questions.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(q => q.LessonId == lessonId))
            .Should().BeFalse("rejected AI payload must never create live questions");
    }

    private WebApplicationFactory<Program> CreateFactoryWithFakeAi(FakeAiHandler handler)
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "d5-internal-key",
                    ["AiService:TimeoutSeconds"] = "5"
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

    private static HttpClient CreateClient(WebApplicationFactory<Program> app, Guid userId, string role)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static async Task<(Guid AdminId, Guid ReviewerId, Guid LessonId)> SeedUsersAndLessonAsync(
        WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var adminId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        db.Users.AddRange(
            new User
            {
                Id = adminId,
                Email = $"d5_admin_{adminId:N}@codebac.test",
                FullName = "D5 Admin",
                Role = UserRole.Admin,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            },
            new User
            {
                Id = reviewerId,
                Email = $"d5_rev_{reviewerId:N}@codebac.test",
                FullName = "D5 Reviewer",
                Role = UserRole.Reviewer,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة D5", TitleEn = $"D5 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة D5", TitleEn = "D5 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس D5",
            TitleEn = "D5 Lesson",
            Content = "Python operators include addition, subtraction, multiplication, division, and exponentiation using **.",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        return (adminId, reviewerId, lesson.Id);
    }
}

