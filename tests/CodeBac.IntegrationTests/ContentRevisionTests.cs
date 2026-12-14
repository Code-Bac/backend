using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace CodeBac.IntegrationTests;

public class ContentRevisionTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ContentRevisionTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    [Fact]
    public async Task NewDraft_AllowsNullContentId()
    {
        var fakeQuestion = new GeneratedQuestionDto(
            QuestionText: "What does len([1, 2, 3]) return?",
            Difficulty: "Easy",
            Options: ["2", "3", "4"],
            CorrectIndex: 1,
            Explanation: "A 3-element list has length 3.");

        using var aiFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAiService>();
                services.AddSingleton<IAiService>(new StubQuestionAiService([fakeQuestion]));
            });
        });

        Guid lessonId;
        Guid adminId;
        Guid reviewerId;
        await using (var scope = aiFactory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await CreateUserAsync(db, UserRole.Admin);
            reviewerId = await CreateUserAsync(db, UserRole.Reviewer);
            var (_, _, lesson) = await CreateCurriculumAsync(db);
            lessonId = lesson.Id;
        }

        var adminClient = CreateAuthClient(aiFactory, adminId, "admin");
        var genResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/ai/generate-questions",
            new GenerateQuestionsRequest(lessonId, 1, "Easy"),
            TestJson.Options);

        genResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var generated = await genResp.Content.ReadFromJsonAsync<GeneratedQuestionsResponse>(TestJson.Options);
        generated!.RevisionsCreated.Should().Be(1);
        var revisionId = generated.RevisionIds.Single();

        await using (var verifyScope = aiFactory.Services.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var saved = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId);
            saved.EntityId.Should().BeNull("new-content revisions must persist content_id = NULL, never Guid.Empty");
        }

        // Visible to reviewer in both list and detail endpoints with entityId = null
        var reviewerClient = CreateAuthClient(aiFactory, reviewerId, "reviewer");
        var listResp = await reviewerClient.GetAsync("/api/v1/review/revisions");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = await listResp.Content.ReadFromJsonAsync<List<RevisionSummaryDto>>(TestJson.Options);
        list!.Should().ContainSingle(r => r.RevisionId == revisionId).Which.EntityId.Should().BeNull();

        var detailResp = await reviewerClient.GetAsync($"/api/v1/review/revisions/{revisionId}");
        detailResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await detailResp.Content.ReadFromJsonAsync<RevisionDetailDto>(TestJson.Options);
        detail!.EntityId.Should().BeNull();

        // Rejects Guid.Empty explicitly
        Action emptyCheck = () => ContentRevisionHelper.EnsureValidEntityId(Guid.Empty);
        emptyCheck.Should().Throw<Exception>();
    }

    [Fact]
    public async Task Approval_CreatesEntity_AndAssignsContentId()
    {
        await using var db = GetDbContext();
        var adminId = await CreateUserAsync(db, UserRole.Admin);
        var reviewerId = await CreateUserAsync(db, UserRole.Reviewer);
        var (_, _, lesson) = await CreateCurriculumAsync(db);

        var snapshot = JsonSerializer.Serialize(new
        {
            lessonId = lesson.Id,
            questionText = "Which keyword defines a function in Python?",
            questionType = "MultipleChoice",
            difficulty = "Easy",
            explanation = "Use def to define functions.",
            options = new[] { "func", "def", "fn" },
            correctIndex = 1
        });

        var revision = new ContentRevision
        {
            EntityType = "question",
            EntityId = null,
            ContentSnapshot = snapshot,
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(revision);
        await db.SaveChangesAsync();

        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, role: "reviewer");
        var approveResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{revision.Id}/approve",
            new { comments = "Approved new question" });

        approveResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using var verifyDb = GetDbContext();
        var updatedRevision = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revision.Id);
        updatedRevision.Status.Should().Be(RevisionStatus.Approved);
        updatedRevision.EntityId.Should().NotBeNull();
        updatedRevision.EntityId.Should().NotBe(Guid.Empty);
        updatedRevision.RevisionNumber.Should().Be(1);

        var createdQuestions = await verifyDb.Questions
            .AsNoTracking()
            .Include(q => q.Options)
            .Where(q => q.LessonId == lesson.Id)
            .ToListAsync();

        createdQuestions.Should().ContainSingle();
        var created = createdQuestions[0];
        created.Id.Should().Be(updatedRevision.EntityId!.Value);
        created.QuestionText.Should().Be("Which keyword defines a function in Python?");
        created.Options.Should().HaveCount(3);
        created.Options.Single(o => o.IsCorrect).OptionText.Should().Be("def");
    }

    [Fact]
    public async Task DoubleApproval_Returns409()
    {
        await using var db = GetDbContext();
        var adminId = await CreateUserAsync(db, UserRole.Admin);
        var reviewerId = await CreateUserAsync(db, UserRole.Reviewer);
        var (_, _, lesson) = await CreateCurriculumAsync(db);

        var revision = new ContentRevision
        {
            EntityType = "exercise",
            EntityId = null,
            ContentSnapshot = JsonSerializer.Serialize(new
            {
                lessonId = lesson.Id,
                title = "Double Approve Exercise",
                description = "Print hello",
                starterCode = "",
                solutionCode = "print('hello')",
                difficulty = "Easy"
            }),
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(revision);
        await db.SaveChangesAsync();

        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, role: "reviewer");

        // Concurrent double approval -> one 204, one 409 REVISION_NOT_PENDING, one entity created
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{revision.Id}/approve", new { comments = "race" })));

        responses.Count(r => r.StatusCode == HttpStatusCode.NoContent).Should().Be(1);
        var conflictResp = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        (await conflictResp.Content.ReadAsStringAsync()).Should().Contain("REVISION_NOT_PENDING");

        // Explicit sequential retry -> also 409 REVISION_NOT_PENDING
        var third = await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{revision.Id}/approve", new { comments = "retry" });
        third.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await third.Content.ReadAsStringAsync()).Should().Contain("REVISION_NOT_PENDING");

        await using var verifyDb = GetDbContext();
        (await verifyDb.Exercises.CountAsync(e => e.LessonId == lesson.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Migration_BackfillsGuidEmptyToNull()
    {
        var explicitConn = Environment.GetEnvironmentVariable("CODEBAC_MIGRATION_TEST_CONNECTION");
        var sharedTestConn = Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION");
        var baseConnection = !string.IsNullOrWhiteSpace(explicitConn) ? explicitConn : sharedTestConn;
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            return;
        }

        var csb = new NpgsqlConnectionStringBuilder(TestConfiguration.EnsureIsolatedTestConnection(baseConnection));
        if (string.IsNullOrWhiteSpace(explicitConn) &&
            csb.Host?.Contains("neon.tech", StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        csb.Database = $"codebac_a8_mig_{Guid.NewGuid():N}";

        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql(csb.ConnectionString, npgsql => npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName))
            .Options;

        await using var db = new CodeBacDbContext(options);
        try
        {
            var migrator = db.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261214212259_AddIdempotencyKeys");

            var userId = Guid.NewGuid();
            var emptyRevId = Guid.NewGuid();
            var populatedRevId = Guid.NewGuid();
            var targetEntityId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""USERS"" (user_id, full_name, email, role, email_verified, is_active, created_at)
                VALUES ({userId}, 'Author', {$"a8mig_{userId:N}@codebac.test"}, 'Admin', true, true, {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""CONTENT_REVISIONS"" (revision_id, content_type, entity_id, revision_number, content_data, created_by, status, created_at)
                VALUES ({emptyRevId}, 'question', {Guid.Empty}, 1, '{{""questionText"":""new""}}', {userId}, 'PendingReview', {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""CONTENT_REVISIONS"" (revision_id, content_type, entity_id, revision_number, content_data, created_by, status, created_at)
                VALUES ({populatedRevId}, 'lesson', {targetEntityId}, 1, '{{""titleEn"":""upd""}}', {userId}, 'PendingReview', {now});");

            await migrator.MigrateAsync();

            var emptyLoaded = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == emptyRevId);
            emptyLoaded.EntityId.Should().BeNull("Guid.Empty sentinel must be backfilled to NULL");

            var populatedLoaded = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == populatedRevId);
            populatedLoaded.EntityId.Should().Be(targetEntityId);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task RevisionNumber_IsMonotonic_PerContent()
    {
        await using var db = GetDbContext();
        var adminId = await CreateUserAsync(db, UserRole.Admin);
        var reviewerId = await CreateUserAsync(db, UserRole.Reviewer);
        var (_, _, lesson) = await CreateCurriculumAsync(db);

        // 1. New lesson draft starts with content_id = null -> gets RevisionNumber = 1 upon approval
        var newRev = new ContentRevision
        {
            EntityType = "question",
            EntityId = null,
            ContentSnapshot = JsonSerializer.Serialize(new
            {
                lessonId = lesson.Id,
                questionText = "Monotonic Q1?",
                options = new[] { "A", "B" },
                correctIndex = 0
            }),
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(newRev);
        await db.SaveChangesAsync();

        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, role: "reviewer");
        (await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{newRev.Id}/approve", new { comments = "v1" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var approvedV1 = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == newRev.Id);
        approvedV1.RevisionNumber.Should().Be(1);
        var questionId = approvedV1.EntityId!.Value;

        // 2. Subsequent allocations for the same (content_type, content_id) yield 2, then 3
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var rev2Num = await ContentRevisionHelper.AllocateNextRevisionNumberAsync(db, "question", questionId);
            rev2Num.Should().Be(2);
            db.ContentRevisions.Add(new ContentRevision
            {
                EntityType = "question",
                EntityId = questionId,
                RevisionNumber = rev2Num,
                ContentSnapshot = "{\"questionText\":\"v2\"}",
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await using (var tx2 = await db.Database.BeginTransactionAsync())
        {
            var rev3Num = await ContentRevisionHelper.AllocateNextRevisionNumberAsync(db, "question", questionId);
            rev3Num.Should().Be(3);

            // Different content item starts at 1 independently
            var otherRevNum = await ContentRevisionHelper.AllocateNextRevisionNumberAsync(db, "question", Guid.NewGuid());
            otherRevNum.Should().Be(1);

            await tx2.RollbackAsync();
        }
    }

    private static HttpClient CreateAuthClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory, Guid userId, string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static async Task<Guid> CreateUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            FullName = $"{role} {id:N}",
            Email = $"a8_{role}_{id:N}@codebac.test",
            Role = role,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Subject Subject, Unit Unit, Lesson Lesson)> CreateCurriculumAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"A8 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "A8 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "A8 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return (subject, unit, lesson);
    }

    private sealed class StubQuestionAiService(IReadOnlyList<GeneratedQuestionDto> questions) : IAiService
    {
        public Task<TutorResponse> AskTutorAsync(TutorRequest request, CancellationToken ct = default) =>
            Task.FromResult(new TutorResponse("ok", []));

        public Task<string> GetCodeFeedbackAsync(string code, string exerciseDescription, CancellationToken ct = default) =>
            Task.FromResult("ok");

        public Task<IReadOnlyList<GeneratedQuestionDto>> GenerateQuestionsAsync(
            Guid lessonId, int count, string? difficulty, CancellationToken ct = default) =>
            Task.FromResult(questions);
    }
}

