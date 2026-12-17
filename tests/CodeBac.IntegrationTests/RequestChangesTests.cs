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

public class RequestChangesTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public RequestChangesTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CommentRequired()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e12cmt");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e12cmt");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, $"cmt_{Guid.NewGuid():N}"));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var blankResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev!.RevisionId}/request-changes",
            new { comments = "   " });
        blankResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var errDoc = JsonDocument.Parse(await blankResp.Content.ReadAsStringAsync()))
        {
            errDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.CommentsRequired);
        }

        var nullResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev.RevisionId}/request-changes",
            new { comments = (string?)null });
        nullResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == rev.RevisionId))
            .Status.Should().Be(RevisionStatus.PendingReview);
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == rev.RevisionId))
            .Should().Be(0);
    }

    [Fact]
    public async Task ResubmitOnlyWhenRequested()
    {
        Guid ownerAdminId;
        Guid otherAdminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            ownerAdminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e12resub1");
            otherAdminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e12resub2");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e12resub");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var ownerClient = _factory.CreateAuthenticatedClient(ownerAdminId, "admin");
        var otherClient = _factory.CreateAuthenticatedClient(otherAdminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");

        var initialToken = $"init_{Guid.NewGuid():N}";
        var revisedToken = $"rev_{Guid.NewGuid():N}";

        var createResp = await ownerClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, initialToken));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        // Request changes
        var reqResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev!.RevisionId}/request-changes",
            new { comments = "Expand examples" });
        reqResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope1 = _factory.Services.CreateScope())
        {
            var db1 = scope1.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var afterReq = await db1.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == rev.RevisionId);
            afterReq.Status.Should().Be(RevisionStatus.ChangesRequested);

            var review = await db1.ContentReviews.AsNoTracking().SingleAsync(rv => rv.RevisionId == rev.RevisionId);
            review.Decision.Should().Be(ReviewDecision.NeedsRevision);
            review.Comments.Should().Be("Expand examples");

            (await db1.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == reviewerId && a.Action == "REVISION_CHANGES_REQUESTED"))
                .Should().Be(1);
        }

        // Non-owner cannot resubmit
        var revisedPayload = ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, revisedToken);
        (await otherClient.PutAsJsonAsync($"/api/v1/admin/revisions/{rev.RevisionId}", revisedPayload))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Owner resubmits
        var resubmitResp = await ownerClient.PutAsJsonAsync($"/api/v1/admin/revisions/{rev.RevisionId}", revisedPayload);
        resubmitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var resubmittedDto = await resubmitResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        resubmittedDto!.Status.Should().Be("PendingReview");

        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var afterResubmit = await db2.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == rev.RevisionId);
        afterResubmit.Status.Should().Be(RevisionStatus.PendingReview);
        afterResubmit.ContentSnapshot.Should().Contain(revisedToken);

        (await db2.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == ownerAdminId && a.Action == "REVISION_RESUBMITTED"))
            .Should().Be(1);
    }

    [Fact]
    public async Task OtherStates_Return409()
    {
        Guid adminId;
        Guid unitId;
        var statusIds = new List<Guid>();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e12st");
            var prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
            unitId = prereqs.UnitId;

            foreach (var status in new[]
            {
                RevisionStatus.Draft,
                RevisionStatus.PendingReview,
                RevisionStatus.Approved,
                RevisionStatus.Rejected
            })
            {
                var r = new ContentRevision
                {
                    EntityType = "lesson",
                    EntityId = null,
                    RevisionNumber = 1,
                    ContentSnapshot = JsonSerializer.Serialize(new { unitId, titleAr = "درس", titleEn = $"State {status}" }),
                    AuthorId = adminId,
                    Status = status,
                    CreatedAt = DateTime.UtcNow
                };
                db.ContentRevisions.Add(r);
                statusIds.Add(r.Id);
            }

            await db.SaveChangesAsync();
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var validPayload = new { unitId, titleAr = "محدث", titleEn = "Attempt Resubmit" };

        foreach (var revId in statusIds)
        {
            var resp = await adminClient.PutAsJsonAsync($"/api/v1/admin/revisions/{revId}", validPayload);
            resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
            using var errDoc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            errDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RevisionNotPending);
        }
    }

    [Fact]
    public async Task SnapshotRevalidated()
    {
        Guid adminId;
        Guid reviewerId;
        Guid revId;
        string originalSnapshot;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e12val");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e12val");
            var prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);

            originalSnapshot = JsonSerializer.Serialize(ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, "orig"));
            var rev = new ContentRevision
            {
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = originalSnapshot,
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = DateTime.UtcNow
            };
            db.ContentRevisions.Add(rev);
            await db.SaveChangesAsync();
            revId = rev.Id;
        }

        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        (await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{revId}/request-changes", new { comments = "Fix" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var badResubmit = await adminClient.PutAsJsonAsync($"/api/v1/admin/revisions/{revId}", new
        {
            titleEn = "Missing unitId and titleAr"
        });
        badResubmit.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var persisted = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revId);
        persisted.Status.Should().Be(RevisionStatus.ChangesRequested);
        persisted.ContentSnapshot.Should().Be(originalSnapshot);
    }

    [Theory]
    [MemberData(nameof(ContentTypeTestMatrix.AllCanonicalTypes), MemberType = typeof(ContentTypeTestMatrix))]
    public async Task FullCycle_AllTypes(string type)
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e12cyc");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e12cyc");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var v1Token = $"v1_{Guid.NewGuid():N}";
        var v2Token = $"v2_{Guid.NewGuid():N}";

        // Create draft -> submit
        var createResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/content/{type}?draft=true",
            ContentTypeTestMatrix.BuildCreatePayload(type, prereqs, v1Token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await adminClient.PostAsync($"/api/v1/admin/revisions/{rev!.RevisionId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Request changes
        (await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev.RevisionId}/request-changes",
            new { comments = $"Needs updates for {type}" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Resubmit revised snapshot
        (await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/revisions/{rev.RevisionId}",
            ContentTypeTestMatrix.BuildCreatePayload(type, prereqs, v2Token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Approve
        (await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev.RevisionId}/approve",
            new { comments = $"Approved resubmitted {type}" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var approved = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == rev.RevisionId);
        approved.Status.Should().Be(RevisionStatus.Approved);
        approved.EntityId.Should().NotBeNull();

        var entityId = approved.EntityId!.Value;
        (await ContentTypeTestMatrix.CountLiveAsync(verifyDb, type, entityId)).Should().Be(1);
        (await ContentTypeTestMatrix.ReadLiveHeadlineAsync(verifyDb, type, entityId))
            .Should().Be(ContentTypeTestMatrix.ExpectedCreateHeadline(type, v2Token));
    }
}

