using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;

namespace CodeBac.IntegrationTests;

public class AdminContentCreateTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminContentCreateTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NoLiveRowBeforeApproval()
    {
        Guid adminId;
        Guid unitId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, unitId) = await SeedSubjectUnitAsync(db);
        }

        var token = $"e6new_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
        {
            unitId,
            titleAr = $"درس جديد {token}",
            titleEn = $"New Lesson {token}",
            orderIndex = 1
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.EntityType.Should().Be("lesson");
        dto.EntityId.Should().BeNull();
        dto.Status.Should().Be("PendingReview");
        dto.AuthorId.Should().Be(adminId);
        dto.RevisionNumber.Should().Be(1);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var liveCount = await verifyDb.Lessons
            .IgnoreQueryFilters()
            .CountAsync(l => l.UnitId == unitId && l.TitleEn == $"New Lesson {token}");
        liveCount.Should().Be(0);

        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "CONTENT_REVISION_CREATED");
        audit.Details.Should().Contain(dto.RevisionId.ToString());
    }

    [Fact]
    public async Task NullContentId_IsPersisted()
    {
        Guid adminId;
        Guid unitId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, unitId) = await SeedSubjectUnitAsync(db);
        }

        var token = $"e6draft_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lessons?draft=true", new
        {
            snapshot = new
            {
                unitId,
                titleAr = $"مسودة {token}",
                titleEn = $"Draft {token}"
            }
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.EntityType.Should().Be("lesson");
        dto.EntityId.Should().BeNull();
        dto.Status.Should().Be("Draft");

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var rev = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == dto.RevisionId);
        rev.EntityId.Should().BeNull();
        rev.EntityType.Should().Be("lesson");
        rev.Status.Should().Be(RevisionStatus.Draft);
        rev.RevisionNumber.Should().Be(1);

        using var doc = JsonDocument.Parse(rev.ContentSnapshot);
        doc.RootElement.GetProperty("titleEn").GetString().Should().Be($"Draft {token}");
    }

    [Fact]
    public async Task ValidationFailure_NoRevision()
    {
        Guid adminId;
        Guid reviewerId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            reviewerId = await SeedUserAsync(db, UserRole.Reviewer);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        // Missing required fields for lesson create
        var badSnapshotResp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
        {
            titleEn = "Missing unitId and titleAr"
        });
        badSnapshotResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Unsupported type
        var badTypeResp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/unknown-type", new
        {
            title = "Anything"
        });
        badTypeResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Reviewer role cannot create content
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var forbiddenResp = await reviewerClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
        {
            titleEn = "Forbidden"
        });
        forbiddenResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.ContentRevisions.CountAsync(r => r.AuthorId == adminId || r.AuthorId == reviewerId)).Should().Be(0);
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId || a.UserId == reviewerId)).Should().Be(0);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e6_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E6 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Guid SubjectId, Guid UnitId)> SeedSubjectUnitAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E6 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E6 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        await db.SaveChangesAsync();
        return (subject.Id, unit.Id);
    }
}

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

public class AdminSoftDeleteTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminSoftDeleteTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HiddenFromStudents()
    {
        Guid adminId;
        Guid studentId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            studentId = await SeedUserAsync(db, UserRole.Student);
            lessonId = await SeedLessonAsync(db);
        }

        var studentClient = _factory.CreateAuthenticatedClient(studentId, "student");
        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task VisibleToAdmin()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db, DateTime.UtcNow.AddMinutes(10));
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var deletedPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=deleted&pageSize=100", TestJson.Options);

        var item = deletedPage!.Items.Single(i => i.Id == lessonId);
        item.IsDeleted.Should().BeTrue();
        item.Status.Should().Be("deleted");
        item.DeletedAt.Should().NotBeNull();
        item.DeletedBy.Should().Be(adminId);
    }

    [Fact]
    public async Task AuditWritten()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "CONTENT_SOFT_DELETED");
        audit.Details.Should().Contain("lesson").And.Contain(lessonId.ToString());
    }

    [Fact]
    public async Task Idempotent()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        DateTime firstDeletedAt;
        using (var scope1 = _factory.Services.CreateScope())
        {
            var db1 = scope1.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var deleted = await db1.Lessons.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == lessonId);
            deleted.IsDeleted.Should().BeTrue();
            firstDeletedAt = deleted.DeletedAt!.Value;
        }

        await Task.Delay(50);

        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope2 = _factory.Services.CreateScope())
        {
            var db2 = scope2.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var afterSecond = await db2.Lessons.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == lessonId);
            afterSecond.DeletedAt.Should().Be(firstDeletedAt);
            afterSecond.DeletedBy.Should().Be(adminId);

            (await db2.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_SOFT_DELETED"))
                .Should().Be(1);
        }

        // Unknown id returns 404
        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{Guid.NewGuid()}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e8_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E8 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SeedLessonAsync(CodeBacDbContext db, DateTime? createdAt = null)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E8 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E8 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس للحذف",
            TitleEn = $"E8 Lesson {Guid.NewGuid():N}",
            OrderIndex = 1,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson.Id;
    }
}

public class AdminRestoreTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminRestoreTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RestoredContent_IsVisible()
    {
        Guid adminId;
        Guid studentId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            studentId = await SeedUserAsync(db, UserRole.Student);
            lessonId = await SeedLessonAsync(db, isDeleted: true, deletedBy: adminId, createdAt: DateTime.UtcNow.AddMinutes(10));
        }

        var studentClient = _factory.CreateAuthenticatedClient(studentId, "student");
        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var restoreResp = await adminClient.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null);
        restoreResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var publishedPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=published&pageSize=100", TestJson.Options);

        var item = publishedPage!.Items.Single(i => i.Id == lessonId);
        item.IsDeleted.Should().BeFalse();
        item.Status.Should().Be("published");
        item.DeletedAt.Should().BeNull();
        item.DeletedBy.Should().BeNull();
    }

    [Fact]
    public async Task IdempotentRestore()
    {
        Guid adminId;
        Guid deletedLessonId;
        Guid activeLessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            deletedLessonId = await SeedLessonAsync(db, isDeleted: true, deletedBy: adminId);
            activeLessonId = await SeedLessonAsync(db, isDeleted: false, deletedBy: null);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{deletedLessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{deletedLessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Restoring an already active item is a no-op returning 204 with no new audit entry
        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{activeLessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Unknown id returns 404
        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{Guid.NewGuid()}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_RESTORED"))
            .Should().Be(1);
    }

    [Fact]
    public async Task AuditWritten()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db, isDeleted: true, deletedBy: adminId);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null);
        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "CONTENT_RESTORED");
        audit.Details.Should().Contain("lesson").And.Contain(lessonId.ToString());
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e9_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E9 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SeedLessonAsync(
        CodeBacDbContext db,
        bool isDeleted,
        Guid? deletedBy,
        DateTime? createdAt = null)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E9 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E9 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس للاستعادة",
            TitleEn = $"E9 Lesson {Guid.NewGuid():N}",
            OrderIndex = 1,
            IsDeleted = isDeleted,
            DeletedAt = isDeleted ? DateTime.UtcNow : null,
            DeletedBy = deletedBy,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson.Id;
    }
}
