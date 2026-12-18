using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Cross-type E16 governance regression matrix spanning RBAC, validation, publish gating,
/// diff computation, request-changes/resubmit, soft delete/restore, re-index enqueueing,
/// and audit-log correlation across all 10 registered content types.
/// </summary>
public class AdminSurfaceMatrixTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminSurfaceMatrixTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [MemberData(nameof(ContentTypeTestMatrix.AllCanonicalTypes), MemberType = typeof(ContentTypeTestMatrix))]
    public async Task FullGovernanceMatrix_AllTenTypes(string type)
    {
        Guid adminId;
        Guid reviewerId;
        Guid studentId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e16m");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e16m");
            studentId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Student, "e16m");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var studentClient = _factory.CreateAuthenticatedClient(studentId, "student");

        var v1Token = $"m1_{Guid.NewGuid():N}";
        var v2Token = $"m2_{Guid.NewGuid():N}";
        var v3Token = $"m3_{Guid.NewGuid():N}";
        var correlationId = $"matrix-{type}-{Guid.NewGuid():N}";

        // 1. RBAC matrix
        (await studentClient.GetAsync($"/api/v1/admin/content/{type}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await studentClient.PostAsJsonAsync($"/api/v1/admin/content/{type}", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await studentClient.GetAsync("/api/v1/review/revisions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await studentClient.GetAsync("/api/v1/admin/audit-log")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await reviewerClient.GetAsync($"/api/v1/admin/content/{type}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await reviewerClient.PostAsJsonAsync($"/api/v1/admin/content/{type}", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewerClient.PutAsJsonAsync($"/api/v1/admin/content/{type}/{Guid.NewGuid()}", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewerClient.DeleteAsync($"/api/v1/admin/content/{type}/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewerClient.PostAsync($"/api/v1/admin/content/{type}/{Guid.NewGuid()}/restore", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewerClient.GetAsync("/api/v1/admin/audit-log")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await adminClient.GetAsync("/api/v1/review/revisions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await adminClient.PostAsJsonAsync($"/api/v1/review/revisions/{Guid.NewGuid()}/approve", new { comments = "nope" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Validation gate
        (await adminClient.PostAsJsonAsync($"/api/v1/admin/content/{type}", new { }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. Create draft -> submit -> diff -> request-changes -> resubmit -> approve (with correlation propagation)
        var createResp = await SendWithCorrelationAsync(
            adminClient, HttpMethod.Post, $"/api/v1/admin/content/{type}?draft=true", correlationId,
            ContentTypeTestMatrix.BuildCreatePayload(type, prereqs, v1Token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createRev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        createRev!.EntityId.Should().BeNull();
        createRev.Status.Should().Be("Draft");

        (await SendWithCorrelationAsync(
            adminClient, HttpMethod.Post, $"/api/v1/admin/revisions/{createRev.RevisionId}/submit", correlationId))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var createDiff = await reviewerClient.GetFromJsonAsync<RevisionDetailDto>(
            $"/api/v1/review/revisions/{createRev.RevisionId}", TestJson.Options);
        createDiff!.Diff.Should().NotBeNullOrEmpty();
        createDiff.Diff.Should().OnlyContain(d => d.ChangeType == "added" && !d.Before.HasValue && d.After.HasValue);

        (await SendWithCorrelationAsync(
            reviewerClient, HttpMethod.Post, $"/api/v1/review/revisions/{createRev.RevisionId}/request-changes", correlationId,
            new { comments = $"Refine {type}" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await SendWithCorrelationAsync(
            adminClient, HttpMethod.Put, $"/api/v1/admin/revisions/{createRev.RevisionId}", correlationId,
            ContentTypeTestMatrix.BuildCreatePayload(type, prereqs, v2Token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Publish gating check before final approval: live entity still does not exist
        using (var gateScope = _factory.Services.CreateScope())
        {
            var gateDb = gateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var pendingRev = await gateDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == createRev.RevisionId);
            pendingRev.EntityId.Should().BeNull();
            pendingRev.Status.Should().Be(RevisionStatus.PendingReview);
        }

        (await SendWithCorrelationAsync(
            reviewerClient, HttpMethod.Post, $"/api/v1/review/revisions/{createRev.RevisionId}/approve", correlationId,
            new { comments = $"Approve {type}" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        Guid entityId;
        using (var postCreateScope = _factory.Services.CreateScope())
        {
            var postCreateDb = postCreateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var approvedCreate = await postCreateDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == createRev.RevisionId);
            approvedCreate.Status.Should().Be(RevisionStatus.Approved);
            approvedCreate.EntityId.Should().NotBeNull();
            entityId = approvedCreate.EntityId!.Value;

            (await ContentTypeTestMatrix.CountLiveAsync(postCreateDb, type, entityId)).Should().Be(1);
            (await ContentTypeTestMatrix.ReadLiveHeadlineAsync(postCreateDb, type, entityId))
                .Should().Be(ContentTypeTestMatrix.ExpectedCreateHeadline(type, v2Token));
            (await postCreateDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == createRev.RevisionId))
                .Should().Be(1);
        }

        // 4. Update -> live stays unchanged -> diff -> approve
        var updateResp = await SendWithCorrelationAsync(
            adminClient, HttpMethod.Put, $"/api/v1/admin/content/{type}/{entityId}", correlationId,
            ContentTypeTestMatrix.BuildDiffUpdatePayload(type, v2Token, v3Token));
        updateResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var updateRev = await updateResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        updateRev!.RevisionNumber.Should().Be(2);

        using (var beforeUpdateScope = _factory.Services.CreateScope())
        {
            var beforeUpdateDb = beforeUpdateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (await ContentTypeTestMatrix.ReadLiveHeadlineAsync(beforeUpdateDb, type, entityId))
                .Should().Be(ContentTypeTestMatrix.ExpectedCreateHeadline(type, v2Token), "live row stays untouched until approval");
        }

        var updateDiff = await reviewerClient.GetFromJsonAsync<RevisionDetailDto>(
            $"/api/v1/review/revisions/{updateRev.RevisionId}", TestJson.Options);
        var (changedField, expectedBefore) = ContentTypeTestMatrix.ExpectedDiffChangedField(type, v2Token);
        var diffRow = updateDiff!.Diff!.Should().ContainSingle().Subject;
        diffRow.Field.Should().Be(changedField);
        diffRow.ChangeType.Should().Be("changed");
        diffRow.Before!.Value.GetString().Should().Be(expectedBefore);
        diffRow.After!.Value.GetString().Should().Be(ContentTypeTestMatrix.ExpectedUpdateHeadline(type, v3Token));

        (await SendWithCorrelationAsync(
            reviewerClient, HttpMethod.Post, $"/api/v1/review/revisions/{updateRev.RevisionId}/approve", correlationId,
            new { comments = $"Approve update {type}" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var afterUpdateScope = _factory.Services.CreateScope())
        {
            var afterUpdateDb = afterUpdateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (await ContentTypeTestMatrix.CountLiveAsync(afterUpdateDb, type, entityId)).Should().Be(1);
            (await ContentTypeTestMatrix.ReadLiveHeadlineAsync(afterUpdateDb, type, entityId))
                .Should().Be(ContentTypeTestMatrix.ExpectedUpdateHeadline(type, v3Token));
            (await afterUpdateDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == updateRev.RevisionId))
                .Should().Be(1);
        }

        // 5. Soft delete -> visible only in admin deleted view -> restore -> visible again
        (await SendWithCorrelationAsync(
            adminClient, HttpMethod.Delete, $"/api/v1/admin/content/{type}/{entityId}", correlationId))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var delScope = _factory.Services.CreateScope())
        {
            var delDb = delScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (await ContentTypeTestMatrix.CountLiveAsync(delDb, type, entityId)).Should().Be(0);
        }

        var deletedList = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            $"/api/v1/admin/content/{type}?status=deleted&pageSize=100", TestJson.Options);
        var deletedRow = deletedList!.Items.Single(x => x.Id == entityId);
        deletedRow.Status.Should().Be("deleted");
        deletedRow.IsDeleted.Should().BeTrue();
        deletedRow.DeletedAt.Should().NotBeNull();
        deletedRow.DeletedBy.Should().Be(adminId);

        (await SendWithCorrelationAsync(
            adminClient, HttpMethod.Post, $"/api/v1/admin/content/{type}/{entityId}/restore", correlationId))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var publishedList = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            $"/api/v1/admin/content/{type}?status=published&pageSize=100", TestJson.Options);
        var restoredRow = publishedList!.Items.Single(x => x.Id == entityId);
        restoredRow.Status.Should().Be("published");
        restoredRow.IsDeleted.Should().BeFalse();
        restoredRow.DeletedAt.Should().BeNull();
        restoredRow.DeletedBy.Should().BeNull();

        // 6. Audit log verification with correlation IDs
        var adminLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={adminId}&pageSize=50", TestJson.Options);
        var reviewerLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={reviewerId}&pageSize=50", TestJson.Options);

        var allLogs = adminLogs!.Items.Concat(reviewerLogs!.Items).ToList();
        allLogs.Should().OnlyContain(l => l.CorrelationId == correlationId);

        allLogs.Select(l => l.Action).Should().Contain([
            "CONTENT_REVISION_CREATED",
            "REVISION_SUBMITTED",
            "REVISION_CHANGES_REQUESTED",
            "REVISION_RESUBMITTED",
            "REVISION_APPROVED",
            "CONTENT_REVISION_UPDATED",
            "CONTENT_SOFT_DELETED",
            "CONTENT_RESTORED"
        ]);
    }

    private static async Task<HttpResponseMessage> SendWithCorrelationAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string correlationId,
        object? payload = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Add("X-Correlation-Id", correlationId);
        if (payload is not null)
        {
            req.Content = JsonContent.Create(payload);
        }

        return await client.SendAsync(req);
    }
}

