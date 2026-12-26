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

public class ReindexMarkerTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReindexMarkerTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Approval_WritesExactlyOneMarker()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e11c");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e11c");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var token = $"e11c_{Guid.NewGuid():N}";

        // 1. Approve create revision -> 1 Pending marker
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createRev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{createRev!.RevisionId}/approve", new { comments = "v1" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        Guid lessonId;
        using (var scope1 = _factory.Services.CreateScope())
        {
            var db1 = scope1.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var approvedCreate = await db1.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == createRev.RevisionId);
            lessonId = approvedCreate.EntityId!.Value;

            var createMarkers = await db1.ContentReindexQueue
                .AsNoTracking()
                .Where(q => q.RevisionId == createRev.RevisionId)
                .ToListAsync();

            var marker = createMarkers.Should().ContainSingle().Subject;
            marker.EntityType.Should().Be("lesson");
            marker.EntityId.Should().Be(lessonId);
            marker.Status.Should().Be("Pending");
            marker.ProcessedAt.Should().BeNull();
        }

        // 2. Approve update revision -> 1 additional Pending marker for that revision
        var updateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/content/lesson/{lessonId}",
            ContentTypeTestMatrix.BuildUpdatePayload("lesson", token));
        updateResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var updateRev = await updateResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{updateRev!.RevisionId}/approve", new { comments = "v2" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var updateMarkers = await db2.ContentReindexQueue
            .AsNoTracking()
            .Where(q => q.EntityId == lessonId)
            .OrderBy(q => q.CreatedAt)
            .ToListAsync();

        updateMarkers.Should().HaveCount(2);
        updateMarkers.Select(m => m.RevisionId).Should().BeEquivalentTo([createRev.RevisionId, updateRev.RevisionId]);
        updateMarkers.Should().OnlyContain(m => m.EntityType == "lesson" && m.Status == "Pending" && m.ProcessedAt == null);
    }

    [Fact]
    public async Task Approval_WhenQueueDisabled_ApprovesWithoutWritingMarker()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "reindex-off");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "reindex-off");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        await using var app = new DisabledReindexTestWebApplicationFactory();

        var adminClient = app.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = app.CreateAuthenticatedClient(reviewerId, "reviewer");
        var token = $"reindexoff_{Guid.NewGuid():N}";

        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createRev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await reviewerClient.PostAsJsonAsync(
                $"/api/v1/review/revisions/{createRev!.RevisionId}/approve",
                new { comments = "queue disabled" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = app.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var approved = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == createRev.RevisionId);
        approved.Status.Should().Be(RevisionStatus.Approved);
        approved.EntityId.Should().NotBeNull();
        (await verifyDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == createRev.RevisionId))
            .Should().Be(0, "the disabled queue producer must not insert marker rows");
    }

    [Fact]
    public async Task RolledBackApproval_WritesNoMarker()
    {
        Guid adminId;
        Guid reviewerId;
        Guid missingUnitId = Guid.NewGuid();
        Guid failingRevisionId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e11crb");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e11crb");

            var rev = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = $"{{\"unitId\":\"{missingUnitId}\",\"titleAr\":\"درس فاشل\",\"titleEn\":\"Missing Parent\"}}",
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = DateTime.UtcNow
            };
            db.ContentRevisions.Add(rev);
            await db.SaveChangesAsync();
            failingRevisionId = rev.Id;
        }

        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var approveResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{failingRevisionId}/approve",
            new { comments = "Should roll back" });

        approveResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var persistedRev = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == failingRevisionId);
        persistedRev.Status.Should().Be(RevisionStatus.PendingReview);
        persistedRev.EntityId.Should().BeNull();

        (await verifyDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == failingRevisionId))
            .Should().Be(0);
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == failingRevisionId))
            .Should().Be(0);
        (await verifyDb.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == reviewerId && a.Details!.Contains(failingRevisionId.ToString())))
            .Should().Be(0);
    }
}

