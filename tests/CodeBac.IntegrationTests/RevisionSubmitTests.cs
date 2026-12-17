using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class RevisionSubmitTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public RevisionSubmitTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidDraft_MovesToPendingReview()
    {
        Guid adminId;
        Guid unitId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, unitId, lessonId) = await SeedCurriculumAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        // 1. Create draft (EntityId == null)
        var createDraftResp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson?draft=true", new
        {
            unitId,
            titleAr = "مسودة جديدة",
            titleEn = "E10 New Draft"
        });
        createDraftResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createDraft = await createDraftResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var submitCreateResp = await adminClient.PostAsync($"/api/v1/admin/revisions/{createDraft!.RevisionId}/submit", null);
        submitCreateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submittedCreate = await submitCreateResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        submittedCreate!.Status.Should().Be("PendingReview");
        submittedCreate.EntityId.Should().BeNull();
        submittedCreate.RevisionNumber.Should().Be(1);

        // 2. Update draft (EntityId != null)
        var updateDraftResp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}?draft=true", new
        {
            titleEn = "E10 Updated Draft"
        });
        updateDraftResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var updateDraft = await updateDraftResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var submitUpdateResp = await adminClient.PostAsync($"/api/v1/admin/revisions/{updateDraft!.RevisionId}/submit", null);
        submitUpdateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submittedUpdate = await submitUpdateResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        submittedUpdate!.Status.Should().Be("PendingReview");
        submittedUpdate.EntityId.Should().Be(lessonId);
        submittedUpdate.RevisionNumber.Should().Be(1);

        // 3. Resubmitting already-pending revision returns 409 REVISION_NOT_PENDING
        var resubmitResp = await adminClient.PostAsync($"/api/v1/admin/revisions/{updateDraft.RevisionId}/submit", null);
        resubmitResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var errDoc = JsonDocument.Parse(await resubmitResp.Content.ReadAsStringAsync());
        errDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RevisionNotPending);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "REVISION_SUBMITTED"))
            .Should().Be(2);
    }

    [Fact]
    public async Task InvalidSnapshot_IsBlocked()
    {
        Guid adminId;
        Guid malformedRevId;
        Guid incompleteCreateRevId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);

            var malformed = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = "{bad-json",
                AuthorId = adminId,
                Status = RevisionStatus.Draft,
                CreatedAt = DateTime.UtcNow
            };
            var incomplete = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = "{\"titleEn\":\"Missing unitId and titleAr\"}",
                AuthorId = adminId,
                Status = RevisionStatus.Draft,
                CreatedAt = DateTime.UtcNow
            };
            db.ContentRevisions.AddRange(malformed, incomplete);
            await db.SaveChangesAsync();
            malformedRevId = malformed.Id;
            incompleteCreateRevId = incomplete.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        (await adminClient.PostAsync($"/api/v1/admin/revisions/{malformedRevId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await adminClient.PostAsync($"/api/v1/admin/revisions/{incompleteCreateRevId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == malformedRevId))
            .Status.Should().Be(RevisionStatus.Draft);
        (await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == incompleteCreateRevId))
            .Status.Should().Be(RevisionStatus.Draft);
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "REVISION_SUBMITTED"))
            .Should().Be(0);
    }

    [Fact]
    public async Task NonOwner_Returns403()
    {
        Guid ownerId;
        Guid otherAdminId;
        Guid unitId;
        Guid deletedLessonId;
        Guid deletedTargetDraftId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            ownerId = await SeedUserAsync(db, UserRole.Admin);
            otherAdminId = await SeedUserAsync(db, UserRole.Admin);
            (_, unitId, var lessonId) = await SeedCurriculumAsync(db);

            var deletedLesson = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = unitId,
                TitleAr = "محذوف",
                TitleEn = "Deleted E10 Lesson",
                OrderIndex = 2,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                DeletedBy = ownerId,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(deletedLesson);
            await db.SaveChangesAsync();
            deletedLessonId = deletedLesson.Id;

            var deletedTargetDraft = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = deletedLessonId,
                RevisionNumber = 1,
                ContentSnapshot = "{\"titleEn\":\"Still Deleted\"}",
                AuthorId = ownerId,
                Status = RevisionStatus.Draft,
                CreatedAt = DateTime.UtcNow
            };
            db.ContentRevisions.Add(deletedTargetDraft);
            await db.SaveChangesAsync();
            deletedTargetDraftId = deletedTargetDraft.Id;
        }

        var ownerClient = _factory.CreateAuthenticatedClient(ownerId, "admin");
        var draftResp = await ownerClient.PostAsJsonAsync("/api/v1/admin/content/lesson?draft=true", new
        {
            unitId,
            titleAr = "ملكية",
            titleEn = "Owner Only Draft"
        });
        draftResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var draft = await draftResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var otherClient = _factory.CreateAuthenticatedClient(otherAdminId, "admin");
        var forbiddenResp = await otherClient.PostAsync($"/api/v1/admin/revisions/{draft!.RevisionId}/submit", null);
        forbiddenResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Unknown revision id returns 404
        (await ownerClient.PostAsync($"/api/v1/admin/revisions/{Guid.NewGuid()}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Update draft whose target entity was soft-deleted returns 404
        (await ownerClient.PostAsync($"/api/v1/admin/revisions/{deletedTargetDraftId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == draft.RevisionId))
            .Status.Should().Be(RevisionStatus.Draft);
    }

    [Fact]
    public async Task RevisionNumbers_AreMonotonic()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, _, lessonId) = await SeedCurriculumAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var draftIds = new List<Guid>();

        for (var i = 1; i <= 5; i++)
        {
            var resp = await adminClient.PutAsJsonAsync($"/api/v1/admin/content/lesson/{lessonId}?draft=true", new
            {
                titleEn = $"Concurrent Update {i}"
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created);
            var dto = await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
            draftIds.Add(dto!.RevisionId);
        }

        var submitTasks = draftIds.Select(async id =>
        {
            using var concurrentClient = _factory.CreateAuthenticatedClient(adminId, "admin");
            return await concurrentClient.PostAsync($"/api/v1/admin/revisions/{id}/submit", null);
        });

        var responses = await Task.WhenAll(submitTasks);
        foreach (var resp in responses)
        {
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var submittedDtos = new List<RevisionSummaryDto>();
        foreach (var resp in responses)
        {
            submittedDtos.Add((await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options))!);
        }

        submittedDtos.Select(d => d.RevisionNumber)
            .OrderBy(n => n)
            .Should().Equal(1, 2, 3, 4, 5);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e10_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E10 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Guid SubjectId, Guid UnitId, Guid LessonId)> SeedCurriculumAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E10 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E10 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس",
            TitleEn = $"E10 Lesson {Guid.NewGuid():N}",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return (subject.Id, unit.Id, lesson.Id);
    }
}

