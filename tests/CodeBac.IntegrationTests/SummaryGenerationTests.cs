using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Glossary;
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
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class SummaryGenerationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SummaryGenerationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GenerateSummary_CreatesPendingRevisions_AndApprovalPublishesSummaryAndGlossary()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, reviewerId, studentId, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");
        var reviewerClient = CreateClient(app, reviewerId, "reviewer");
        var studentClient = CreateClient(app, studentId, "student");

        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-summary",
            new GenerateSummaryRequest(lessonId, StartPage: 10, EndPage: 14, PdfFile: "Programming-ArtificialIntelligence-Ar-EB-part1_compressed.pdf", IncludeGlossary: true),
            TestJson.Options);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<GeneratedSummaryResponse>(TestJson.Options);
        result.Should().NotBeNull();
        result!.LessonId.Should().Be(lessonId);
        result.SummaryRevisionId.Should().NotBeEmpty();
        result.GlossaryRevisionIds.Should().HaveCount(2);

        var outbound = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/internal/summarize-pdf").Subject;
        using (var reqDoc = JsonDocument.Parse(outbound.Body!))
        {
            reqDoc.RootElement.GetProperty("unit").GetString().Should().Be("وحدة الأمن السيبراني");
            reqDoc.RootElement.GetProperty("lessonTitle").GetString().Should().Be("درس التشفير");
            reqDoc.RootElement.GetProperty("subject").GetString().Should().Be("البرمجة والذكاء الاصطناعي");
            reqDoc.RootElement.GetProperty("startPage").GetInt32().Should().Be(10);
            reqDoc.RootElement.GetProperty("endPage").GetInt32().Should().Be(14);
            reqDoc.RootElement.GetProperty("pdfFile").GetString().Should().Be("Programming-ArtificialIntelligence-Ar-EB-part1_compressed.pdf");
        }

        // Before approval: pending revisions exist, nothing is live yet, and audit log is recorded
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

            var allIds = new List<Guid> { result.SummaryRevisionId };
            allIds.AddRange(result.GlossaryRevisionIds);

            var revisions = await db.ContentRevisions.AsNoTracking()
                .Where(r => allIds.Contains(r.Id))
                .ToListAsync();
            revisions.Should().HaveCount(3);
            revisions.Should().OnlyContain(r => r.EntityId == null && r.Status == RevisionStatus.PendingReview);

            var audit = await db.AuditLogs.AsNoTracking()
                .FirstOrDefaultAsync(a => a.UserId == adminId && a.Action == "AI_SUMMARY_GENERATED");
            audit.Should().NotBeNull();
            audit!.Details.Should().Contain(result.SummaryRevisionId.ToString());
        }

        var beforeSummary = await studentClient.GetFromJsonAsync<LessonSummaryContentDto>(
            $"/api/v1/lessons/{lessonId}/summary", TestJson.Options);
        beforeSummary!.Summaries.Should().BeEmpty();

        // Approve summary + glossary revisions through the review pipeline
        (await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{result.SummaryRevisionId}/approve",
            new ApproveRevisionRequest("Summary looks accurate."))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        foreach (var glossaryRevId in result.GlossaryRevisionIds)
        {
            (await reviewerClient.PostAsJsonAsync(
                $"/api/v1/review/revisions/{glossaryRevId}/approve",
                new ApproveRevisionRequest("Term definition verified."))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        // After approval: student sees formatted summary + main points and glossary terms
        var afterSummary = await studentClient.GetFromJsonAsync<LessonSummaryContentDto>(
            $"/api/v1/lessons/{lessonId}/summary", TestJson.Options);
        var card = afterSummary!.Summaries.Should().ContainSingle().Subject;
        card.Content.Should().Contain("أساسيات التشفير");
        card.Content.Should().Contain("### النقاط الرئيسية");
        card.Content.Should().Contain("- التشفير المتماثل يستخدم مفتاحًا واحدًا");

        var glossaryResp = await studentClient.GetFromJsonAsync<PagedResult<GlossaryTermDto>>(
            $"/api/v1/glossary?lessonId={lessonId}", TestJson.Options);
        glossaryResp!.Items.Select(t => t.TermAr)
            .Should().Contain(["التشفير المتماثل", "المفتاح العام"]);
    }

    [Fact]
    public async Task GenerateSummary_IncludeGlossaryFalse_CreatesOnlySummaryRevision()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, _, _, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");

        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-summary",
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, IncludeGlossary: false),
            TestJson.Options);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await resp.Content.ReadFromJsonAsync<GeneratedSummaryResponse>(TestJson.Options);
        result!.SummaryRevisionId.Should().NotBeEmpty();
        result.GlossaryRevisionIds.Should().BeEmpty();
    }

    [Fact]
    public async Task GenerateSummary_ValidationErrors_Return400()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, _, _, lessonId) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");

        foreach (var bad in new[]
        {
            new GenerateSummaryRequest(lessonId, StartPage: 0, EndPage: 2),
            new GenerateSummaryRequest(lessonId, StartPage: 5, EndPage: 4),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 102),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, PdfFile: "../secret.pdf"),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, PdfFile: "dir\\file.pdf"),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, PdfFile: "C:file.pdf"),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, PdfFile: "bad\0file.pdf"),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, PdfFile: "../../etc/passwd"),
            new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, PdfFile: "not-allowed.pdf")
        })
        {
            var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-summary", bad, TestJson.Options);
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        fakeHandler.CapturedRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task GenerateSummary_MissingLesson_Returns404()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (adminId, _, _, _) = await SeedUsersAndLessonAsync(app);
        var adminClient = CreateClient(app, adminId, "admin");

        var resp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-summary",
            new GenerateSummaryRequest(Guid.NewGuid(), StartPage: 1, EndPage: 2),
            TestJson.Options);

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        fakeHandler.CapturedRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task GenerateSummary_AiUnavailable_Returns503()
    {
        // 1. Upstream AI returns 503
        var failingHandler = new FakeAiHandler { ForceSummaryFailure = true };
        await using (var app = CreateFactoryWithFakeAi(failingHandler))
        {
            var (adminId, _, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-summary",
                new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3, IncludeGlossary: true),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            var body = await resp.Content.ReadAsStringAsync();
            body.Should().Contain(ErrorCodes.AiUnavailable);

            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (await db.ContentRevisions.AsNoTracking().AnyAsync(r => r.AuthorId == adminId))
                .Should().BeFalse();
        }

        // 2. Unconfigured AI (BaseUrl empty) -> 503 AI_UNAVAILABLE
        await using (var unconfiguredApp = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "",
                    ["AiService:InternalKey"] = ""
                });
            });
        }))
        {
            var (adminId, _, _, lessonId) = await SeedUsersAndLessonAsync(unconfiguredApp);
            var adminClient = CreateClient(unconfiguredApp, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-summary",
                new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            var body = await resp.Content.ReadAsStringAsync();
            body.Should().Contain(ErrorCodes.AiUnavailable);
            body.Should().Contain("not_configured");
        }
    }

    [Fact]
    public async Task GenerateSummary_EmptySummaryReturns503_AndDeduplicatesConceptsAndCapsPoints()
    {
        // 1. Empty summary payload -> 503 AI_UNAVAILABLE with zero revisions
        var emptyHandler = new FakeAiHandler
        {
            RawSummaryResponseOverride = """{"lessonTitle":"","summary":"   ","mainPoints":[],"keyConcepts":[]}"""
        };
        await using (var app = CreateFactoryWithFakeAi(emptyHandler))
        {
            var (adminId, _, _, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-summary",
                new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 2, IncludeGlossary: true),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await resp.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.AiUnavailable);
        }

        // 2. Sanitizes blank entries, deduplicates concepts case-insensitively, and caps mainPoints at 20
        var noisyPoints = string.Join(",", Enumerable.Range(1, 25).Select(i => $"\"Point {i}\"")) + ",\"   \"";
        var noisyHandler = new FakeAiHandler
        {
            RawSummaryResponseOverride = $$"""
                {
                  "lessonTitle": "",
                  "summary": "ملخص منظم.",
                  "mainPoints": [{{noisyPoints}}],
                  "keyConcepts": [
                    {"term": "API", "definition": "First def"},
                    {"term": "api", "definition": "Duplicate def should be dropped"},
                    {"term": "  ", "definition": "Blank term should be dropped"},
                    {"term": "HTTP", "definition": "   "}
                  ]
                }
                """
        };
        await using (var app = CreateFactoryWithFakeAi(noisyHandler))
        {
            var (adminId, reviewerId, studentId, lessonId) = await SeedUsersAndLessonAsync(app);
            var adminClient = CreateClient(app, adminId, "admin");
            var reviewerClient = CreateClient(app, reviewerId, "reviewer");
            var studentClient = CreateClient(app, studentId, "student");

            var resp = await adminClient.PostAsJsonAsync(
                "/api/v1/admin/ai/generate-summary",
                new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 2, IncludeGlossary: true),
                TestJson.Options);

            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var result = await resp.Content.ReadFromJsonAsync<GeneratedSummaryResponse>(TestJson.Options);
            result!.GlossaryRevisionIds.Should().HaveCount(1, "blank and duplicate concepts must be filtered out");

            (await reviewerClient.PostAsJsonAsync(
                $"/api/v1/review/revisions/{result.SummaryRevisionId}/approve",
                new ApproveRevisionRequest("ok"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

            var summary = await studentClient.GetFromJsonAsync<LessonSummaryContentDto>(
                $"/api/v1/lessons/{lessonId}/summary", TestJson.Options);
            var content = summary!.Summaries.Single().Content;
            content.Should().Contain("- Point 20");
            content.Should().NotContain("- Point 21");
        }
    }

    [Fact]
    public async Task GenerateSummary_NonAdmin_Returns403()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (_, reviewerId, studentId, lessonId) = await SeedUsersAndLessonAsync(app);
        var studentClient = CreateClient(app, studentId, "student");
        var reviewerClient = CreateClient(app, reviewerId, "reviewer");

        var req = new GenerateSummaryRequest(lessonId, StartPage: 1, EndPage: 3);
        (await studentClient.PostAsJsonAsync("/api/v1/admin/ai/generate-summary", req, TestJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewerClient.PostAsJsonAsync("/api/v1/admin/ai/generate-summary", req, TestJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        fakeHandler.CapturedRequests.Should().BeEmpty();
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
                    ["AiService:InternalKey"] = "ai5-internal-key",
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

    private static async Task<(Guid AdminId, Guid ReviewerId, Guid StudentId, Guid LessonId)> SeedUsersAndLessonAsync(
        WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var adminId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        var studentId = Guid.NewGuid();
        db.Users.AddRange(
            new User
            {
                Id = adminId,
                Email = $"ai5_admin_{adminId:N}@codebac.test",
                FullName = "AI5 Admin",
                Role = UserRole.Admin,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            },
            new User
            {
                Id = reviewerId,
                Email = $"ai5_rev_{reviewerId:N}@codebac.test",
                FullName = "AI5 Reviewer",
                Role = UserRole.Reviewer,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            },
            new User
            {
                Id = studentId,
                Email = $"ai5_stu_{studentId:N}@codebac.test",
                FullName = "AI5 Student",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "البرمجة والذكاء الاصطناعي", TitleEn = $"AI5 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة الأمن السيبراني", TitleEn = "Cybersecurity Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس التشفير", TitleEn = "Encryption Lesson", Content = "Encryption protects data in transit and at rest using symmetric and asymmetric keys.", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        return (adminId, reviewerId, studentId, lesson.Id);
    }
}
