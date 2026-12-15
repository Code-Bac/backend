using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class LessonSummaryTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public LessonSummaryTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Published_IsReturned()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var authorId = await SeedUserAsync(db, UserRole.Admin);
        var studentId = await SeedUserAsync(db, UserRole.Student);
        var lesson = await SeedLessonAsync(db);

        var activeCard1 = new Summary
        {
            LessonId = lesson.Id,
            Scope = SummaryScope.Lesson,
            Content = "Published Card 1: Variables store data.",
            CreatedAt = DateTime.UtcNow.AddMinutes(-2)
        };
        var activeCard2 = new Summary
        {
            LessonId = lesson.Id,
            Scope = SummaryScope.Unit,
            Content = "Published Card 2: Unit recap.",
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        };
        var deletedCard = new Summary
        {
            LessonId = lesson.Id,
            Scope = SummaryScope.Lesson,
            Content = "SOFT_DELETED_SUMMARY_SECRET",
            IsDeleted = true,
            DeletedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        // A pending draft revision for this lesson must never leak into student responses
        var draftRevision = new ContentRevision
        {
            EntityType = "summary",
            EntityId = lesson.Id,
            RevisionNumber = 2,
            ContentSnapshot = """{"content":"UNPUBLISHED_DRAFT_SECRET"}""",
            AuthorId = authorId,
            Status = RevisionStatus.Draft,
            CreatedAt = DateTime.UtcNow
        };

        db.Summaries.AddRange(activeCard1, activeCard2, deletedCard);
        db.ContentRevisions.Add(draftRevision);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/lessons/{lesson.Id}/summary");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var raw = await resp.Content.ReadAsStringAsync();
        raw.Should().NotContain("SOFT_DELETED_SUMMARY_SECRET");
        raw.Should().NotContain("UNPUBLISHED_DRAFT_SECRET");

        var dto = await resp.Content.ReadFromJsonAsync<LessonSummaryContentDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.LessonId.Should().Be(lesson.Id);
        dto.LessonTitleAr.Should().Be(lesson.TitleAr);
        dto.LessonTitleEn.Should().Be(lesson.TitleEn);
        dto.Summaries.Should().HaveCount(2);
        dto.Summaries.Select(s => s.Id).Should().ContainInOrder(activeCard1.Id, activeCard2.Id);
    }

    [Fact]
    public async Task Unpublished_Returns404()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var authorId = await SeedUserAsync(db, UserRole.Admin);
        var studentId = await SeedUserAsync(db, UserRole.Student);
        var draftLessonId = Guid.NewGuid();

        db.ContentRevisions.Add(new ContentRevision
        {
            EntityType = "lesson",
            EntityId = draftLessonId,
            RevisionNumber = 1,
            ContentSnapshot = """{"titleEn":"Draft Lesson","summary":"DRAFT_ONLY_SECRET"}""",
            AuthorId = authorId,
            Status = RevisionStatus.Draft,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/lessons/{draftLessonId}/summary");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("DRAFT_ONLY_SECRET");

        // Unknown lesson ID also returns 404
        (await client.GetAsync($"/api/v1/lessons/{Guid.NewGuid()}/summary"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SoftDeleted_Returns404()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedUserAsync(db, UserRole.Student);
        var deletedLesson = await SeedLessonAsync(db, softDeletedLesson: true);
        var lessonInDeletedUnit = await SeedLessonAsync(db, softDeletedUnit: true);
        var lessonInDeletedSubject = await SeedLessonAsync(db, softDeletedSubject: true);

        db.Summaries.AddRange(
            new Summary { LessonId = deletedLesson.Id, Scope = SummaryScope.Lesson, Content = "Deleted lesson card", CreatedAt = DateTime.UtcNow },
            new Summary { LessonId = lessonInDeletedUnit.Id, Scope = SummaryScope.Lesson, Content = "Deleted unit card", CreatedAt = DateTime.UtcNow },
            new Summary { LessonId = lessonInDeletedSubject.Id, Scope = SummaryScope.Lesson, Content = "Deleted subject card", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        (await client.GetAsync($"/api/v1/lessons/{deletedLesson.Id}/summary"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/lessons/{lessonInDeletedUnit.Id}/summary"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/lessons/{lessonInDeletedSubject.Id}/summary"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c3_{id:N}@codebac.test",
            Role = role,
            FullName = $"C3 User {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Lesson> SeedLessonAsync(
        CodeBacDbContext db,
        bool softDeletedLesson = false,
        bool softDeletedUnit = false,
        bool softDeletedSubject = false)
    {
        var subject = new Subject
        {
            TitleAr = "مادة C3",
            TitleEn = $"C3 Subject {Guid.NewGuid():N}",
            IsDeleted = softDeletedSubject,
            DeletedAt = softDeletedSubject ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = "وحدة C3",
            TitleEn = "C3 Unit",
            OrderIndex = 1,
            IsDeleted = softDeletedUnit,
            DeletedAt = softDeletedUnit ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = "درس C3",
            TitleEn = "C3 Lesson",
            OrderIndex = 1,
            IsDeleted = softDeletedLesson,
            DeletedAt = softDeletedLesson ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }
}

