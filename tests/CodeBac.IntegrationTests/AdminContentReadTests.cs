using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AdminContentReadTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminContentReadTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Filters()
    {
        Guid publishedId;
        Guid deletedId;
        Guid pendingRevId;
        Guid draftRevId;
        var token = $"e5flt_{Guid.NewGuid():N}";

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var adminId = await SeedUserAsync(db, UserRole.Admin);
            var (_, unit) = await SeedSubjectUnitAsync(db);

            var pub = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = unit.Id,
                TitleAr = $"منشور {token}",
                TitleEn = $"Published {token}",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow.AddMinutes(10)
            };
            var del = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = unit.Id,
                TitleAr = $"محذوف {token}",
                TitleEn = $"Deleted {token}",
                OrderIndex = 2,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                DeletedBy = adminId,
                CreatedAt = DateTime.UtcNow.AddMinutes(11)
            };
            db.Lessons.AddRange(pub, del);

            var pending = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = JsonSerializer.Serialize(new
                {
                    unitId = unit.Id,
                    titleAr = $"معلق {token}",
                    titleEn = $"Pending {token}"
                }),
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = DateTime.UtcNow.AddMinutes(12)
            };
            var draft = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = JsonSerializer.Serialize(new
                {
                    unitId = unit.Id,
                    titleAr = $"مسودة {token}",
                    titleEn = $"Draft {token}"
                }),
                AuthorId = adminId,
                Status = RevisionStatus.Draft,
                CreatedAt = DateTime.UtcNow.AddMinutes(13)
            };
            db.ContentRevisions.AddRange(pending, draft);
            await db.SaveChangesAsync();

            publishedId = pub.Id;
            deletedId = del.Id;
            pendingRevId = pending.Id;
            draftRevId = draft.Id;
        }

        // Student and parent are rejected; admin and reviewer are allowed
        (await _factory.CreateAuthenticatedClient(Guid.NewGuid(), "student")
                .GetAsync("/api/v1/admin/content/lesson"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await _factory.CreateAuthenticatedClient(Guid.NewGuid(), "parent")
                .GetAsync("/api/v1/admin/content/lesson"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var adminClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "reviewer");

        // Reviewer remains blocked from admin-only AdminController actions
        (await reviewerClient.GetAsync("/api/v1/admin/users"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Published filter
        var pubPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=published&pageSize=100", TestJson.Options);
        pubPage!.Items.Should().Contain(i => i.Id == publishedId && i.Status == "published" && !i.IsDeleted);
        pubPage.Items.Should().NotContain(i => i.Id == deletedId);
        pubPage.Items.Should().NotContain(i => i.RevisionId == pendingRevId);

        // Deleted filter
        var delPage = await reviewerClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lessons?status=deleted&pageSize=100", TestJson.Options);
        delPage!.Items.Should().Contain(i => i.Id == deletedId && i.Status == "deleted" && i.IsDeleted);
        delPage.Items.Should().NotContain(i => i.Id == publishedId);

        // Pending filter
        var pendPage = await reviewerClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=pending&pageSize=100", TestJson.Options);
        pendPage!.Items.Should().Contain(i =>
            i.RevisionId == pendingRevId &&
            i.Status == "pending" &&
            i.Title == $"Pending {token}");
        pendPage.Items.Should().NotContain(i => i.Id == publishedId);
        pendPage.Items.Should().NotContain(i => i.RevisionId == draftRevId);

        // Draft filter
        var draftPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=draft&pageSize=100", TestJson.Options);
        draftPage!.Items.Should().Contain(i =>
            i.RevisionId == draftRevId &&
            i.Status == "draft" &&
            i.Title == $"Draft {token}");
        draftPage.Items.Should().NotContain(i => i.RevisionId == pendingRevId);

        // Default ("all") includes published, deleted, pending, and draft new content
        var allPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?pageSize=100", TestJson.Options);
        allPage!.Items.Select(i => i.Id).Should().Contain(new[] { publishedId, deletedId, pendingRevId, draftRevId });

        // Invalid status returns 400 VALIDATION_ERROR
        var badStatusResp = await adminClient.GetAsync("/api/v1/admin/content/lesson?status=archived");
        badStatusResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var errDoc = JsonDocument.Parse(await badStatusResp.Content.ReadAsStringAsync());
        errDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Pagination()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var (_, unit) = await SeedSubjectUnitAsync(db);

            for (var i = 0; i < 4; i++)
            {
                db.Lessons.Add(new Lesson
                {
                    Id = Guid.NewGuid(),
                    UnitId = unit.Id,
                    TitleAr = $"درس {i}",
                    TitleEn = $"PageLesson {i} {Guid.NewGuid():N}",
                    OrderIndex = i + 1,
                    CreatedAt = DateTime.UtcNow.AddMinutes(i)
                });
            }
            await db.SaveChangesAsync();
        }

        var adminClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "admin");

        var p1Resp = await adminClient.GetAsync("/api/v1/admin/content/lesson?status=published&page=1&pageSize=2");
        p1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var p1 = await p1Resp.Content.ReadFromJsonAsync<PagedResult<AdminContentItemDto>>(TestJson.Options);
        p1!.Page.Should().Be(1);
        p1.PageSize.Should().Be(2);
        p1.Items.Should().HaveCount(2);
        p1.TotalCount.Should().BeGreaterThanOrEqualTo(4);
        p1.HasNextPage.Should().BeTrue();

        var p2 = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=published&page=2&pageSize=2", TestJson.Options);
        p2!.Items.Should().HaveCount(2);
        p2.Items.Select(x => x.Id).Should().NotIntersectWith(p1.Items.Select(x => x.Id));

        (await adminClient.GetAsync("/api/v1/admin/content/lesson?page=1&pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task DeletedRowsVisibleToAdmin()
    {
        Guid deletedLessonId;
        Guid adminId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            var (_, unit) = await SeedSubjectUnitAsync(db);

            var deletedLesson = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = unit.Id,
                TitleAr = "درس محذوف",
                TitleEn = $"Hidden From Students {Guid.NewGuid():N}",
                OrderIndex = 1,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                DeletedBy = adminId,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(deletedLesson);
            await db.SaveChangesAsync();
            deletedLessonId = deletedLesson.Id;
        }

        // Student endpoint returns 404
        var studentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "student");
        (await studentClient.GetAsync($"/api/v1/lessons/{deletedLessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Admin endpoint exposes it with IsDeleted = true and metadata
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var page = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=deleted&pageSize=100", TestJson.Options);

        var row = page!.Items.Single(i => i.Id == deletedLessonId);
        row.IsDeleted.Should().BeTrue();
        row.DeletedAt.Should().NotBeNull();
        row.DeletedBy.Should().Be(adminId);
        row.Status.Should().Be("deleted");
    }

    [Fact]
    public async Task UnsupportedType_Returns400()
    {
        var adminClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "admin");
        var resp = await adminClient.GetAsync("/api/v1/admin/content/not-a-type");
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e5_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E5 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Subject Subject, Unit Unit)> SeedSubjectUnitAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E5 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E5 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        await db.SaveChangesAsync();
        return (subject, unit);
    }
}

