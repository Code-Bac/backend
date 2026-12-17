using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AdminContentUpdateTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminContentUpdateTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RevisionCreated()
    {
        Guid adminId;
        Guid lessonId;
        Guid examId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            var (subject, _, lesson) = await SeedCurriculumAsync(db);
            lessonId = lesson.Id;

            var exam = new MockExam
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                Title = "E7 Exam",
                DurationMinutes = 60,
                CreatedAt = DateTime.UtcNow
            };
            db.MockExams.Add(exam);
            await db.SaveChangesAsync();
            examId = exam.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}", new
        {
            titleEn = "Proposed Updated Lesson",
            titleAr = "درس محدث مقترح"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.EntityType.Should().Be("lesson");
        dto.EntityId.Should().Be(lessonId);
        dto.Status.Should().Be("PendingReview");
        dto.AuthorId.Should().Be(adminId);
        dto.RevisionNumber.Should().Be(1);

        // Also verify expanded content types (e.g. hyphenated mock-exam) work on update
        var examResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/mock-exam/{examId}", new
        {
            title = "Updated Exam Title"
        });
        examResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var examDto = await examResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        examDto!.EntityType.Should().Be("mock-exam");
        examDto.EntityId.Should().Be(examId);
        examDto.RevisionNumber.Should().Be(1);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .Where(a => a.UserId == adminId && a.Action == "CONTENT_REVISION_UPDATED")
            .ToListAsync();
        audit.Should().HaveCount(2);
        audit.Should().Contain(a => a.Details != null && a.Details.Contains(dto.RevisionId.ToString()) && a.Details.Contains(lessonId.ToString()));
    }

    [Fact]
    public async Task LiveRowUnchanged()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, _, var lesson) = await SeedCurriculumAsync(db, originalTitleEn: "Immutable Live Title");
            lessonId = lesson.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}", new
        {
            titleEn = "Completely Different Pending Title"
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var live = await verifyDb.Lessons.AsNoTracking().SingleAsync(l => l.Id == lessonId);
        live.TitleEn.Should().Be("Immutable Live Title");
    }

    [Fact]
    public async Task RevisionNumberIncrements()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, _, var lesson) = await SeedCurriculumAsync(db);
            lessonId = lesson.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        var firstResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}", new { titleEn = "Rev 1" });
        firstResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var firstDto = await firstResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        firstDto!.RevisionNumber.Should().Be(1);
        firstDto.Status.Should().Be("PendingReview");

        // Draft update gets placeholder RevisionNumber 1 (column default) and does not consume the pending revision sequence
        var draftResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}?draft=true", new { titleEn = "Draft Only" });
        draftResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var draftDto = await draftResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        draftDto!.RevisionNumber.Should().Be(1);
        draftDto.Status.Should().Be("Draft");

        var secondResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}", new { titleEn = "Rev 2" });
        secondResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var secondDto = await secondResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        secondDto!.RevisionNumber.Should().Be(2);
        secondDto.Status.Should().Be("PendingReview");
    }

    [Fact]
    public async Task UnknownId_Returns404()
    {
        Guid adminId;
        Guid deletedLessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, _, var lesson) = await SeedCurriculumAsync(db, isDeleted: true, deletedBy: adminId);
            deletedLessonId = lesson.Id;
        }

        var missingId = Guid.NewGuid();
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        var missingResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{missingId}", new { titleEn = "Nope" });
        missingResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var deletedResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{deletedLessonId}", new { titleEn = "Deleted" });
        deletedResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.ContentRevisions.CountAsync(r => r.AuthorId == adminId)).Should().Be(0);
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId)).Should().Be(0);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e7_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E7 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Subject Subject, Unit Unit, Lesson Lesson)> SeedCurriculumAsync(
        CodeBacDbContext db,
        string originalTitleEn = "E7 Original Lesson",
        bool isDeleted = false,
        Guid? deletedBy = null)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E7 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E7 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس أصلي",
            TitleEn = originalTitleEn,
            OrderIndex = 1,
            IsDeleted = isDeleted,
            DeletedAt = isDeleted ? DateTime.UtcNow : null,
            DeletedBy = deletedBy,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return (subject, unit, lesson);
    }
}

