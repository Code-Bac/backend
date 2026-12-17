using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ReviewPipelineTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReviewPipelineTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [MemberData(nameof(ContentTypeTestMatrix.AllCanonicalTypes), MemberType = typeof(ContentTypeTestMatrix))]
    public async Task CreateSubmitApprove_And_UpdateSubmitApprove_AllTenTypes(string type)
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e11a");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e11a");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var token = $"e11a_{Guid.NewGuid():N}";

        // 1. Create draft -> submit -> approve
        var createResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/admin/content/{type}?draft=true",
            ContentTypeTestMatrix.BuildCreatePayload(type, prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdDraft = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await adminClient.PostAsync($"/api/v1/admin/revisions/{createdDraft!.RevisionId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var approveCreateResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{createdDraft.RevisionId}/approve",
            new { comments = $"Approved create {type}" });
        approveCreateResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        Guid liveEntityId;
        using (var verifyCreateScope = _factory.Services.CreateScope())
        {
            var verifyDb = verifyCreateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var rev = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == createdDraft.RevisionId);
            rev.Status.Should().Be(RevisionStatus.Approved);
            rev.EntityType.Should().Be(type);
            rev.EntityId.Should().NotBeNull();
            rev.RevisionNumber.Should().Be(1);
            liveEntityId = rev.EntityId!.Value;

            (await ContentTypeTestMatrix.CountLiveAsync(verifyDb, type, liveEntityId)).Should().Be(1);
            (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == createdDraft.RevisionId && rv.Decision == ReviewDecision.Approved))
                .Should().Be(1);
            (await verifyDb.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == reviewerId && a.Action == "REVISION_APPROVED" && a.Details!.Contains(createdDraft.RevisionId.ToString())))
                .Should().Be(1);
        }

        // 2. Update draft -> submit -> approve (no duplicate row, RevisionNumber == 2)
        var updateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/content/{type}/{liveEntityId}?draft=true",
            ContentTypeTestMatrix.BuildUpdatePayload(type, token));
        updateResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var updateDraft = await updateResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await adminClient.PostAsync($"/api/v1/admin/revisions/{updateDraft!.RevisionId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var approveUpdateResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{updateDraft.RevisionId}/approve",
            new { comments = $"Approved update {type}" });
        approveUpdateResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyUpdateScope = _factory.Services.CreateScope();
        var verifyUpdateDb = verifyUpdateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var approvedUpdate = await verifyUpdateDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == updateDraft.RevisionId);
        approvedUpdate.Status.Should().Be(RevisionStatus.Approved);
        approvedUpdate.EntityId.Should().Be(liveEntityId);
        approvedUpdate.RevisionNumber.Should().Be(2);
        (await ContentTypeTestMatrix.CountLiveAsync(verifyUpdateDb, type, liveEntityId)).Should().Be(1);
        (await ContentTypeTestMatrix.ReadLiveHeadlineAsync(verifyUpdateDb, type, liveEntityId))
            .Should().Be(ContentTypeTestMatrix.ExpectedUpdateHeadline(type, token));
        (await verifyUpdateDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == updateDraft.RevisionId && rv.Decision == ReviewDecision.Approved))
            .Should().Be(1);
        (await verifyUpdateDb.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == reviewerId && a.Action == "REVISION_APPROVED" && a.Details!.Contains(updateDraft.RevisionId.ToString())))
            .Should().Be(1);
    }

    [Fact]
    public async Task DoubleApproval_Returns409()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e11adup");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e11adup");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var token = $"e11adup_{Guid.NewGuid():N}";

        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/summary",
            ContentTypeTestMatrix.BuildCreatePayload("summary", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        (await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{rev!.RevisionId}/approve", new { comments = "1st" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var secondResp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev.RevisionId}/approve",
            new { comments = "2nd" });
        secondResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var errDoc = JsonDocument.Parse(await secondResp.Content.ReadAsStringAsync());
        errDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RevisionNotPending);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var approved = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == rev.RevisionId);
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == rev.RevisionId)).Should().Be(1);
        (await ContentTypeTestMatrix.CountLiveAsync(verifyDb, "summary", approved.EntityId!.Value)).Should().Be(1);
    }
}

