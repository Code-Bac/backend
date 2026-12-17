using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ReviewDiffTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReviewDiffTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [MemberData(nameof(ContentTypeTestMatrix.AllCanonicalTypes), MemberType = typeof(ContentTypeTestMatrix))]
    public async Task RevisionDetail_ComputesDiff_ForCreateAndUpdate_AllTenTypes(string type)
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e11b");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e11b");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var createToken = $"c_{Guid.NewGuid():N}";
        var updateToken = $"u_{Guid.NewGuid():N}";

        // 1. Create revision -> every field is reported as "added"
        var createPayload = ContentTypeTestMatrix.BuildCreatePayload(type, prereqs, createToken);
        var createResp = await adminClient.PostAsJsonAsync($"/api/v1/admin/content/{type}", createPayload);
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createRev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var createDetail = await reviewerClient.GetFromJsonAsync<RevisionDetailDto>(
            $"/api/v1/review/revisions/{createRev!.RevisionId}", TestJson.Options);
        createDetail.Should().NotBeNull();
        createDetail!.Diff.Should().NotBeNull();

        using var createPayloadDoc = JsonDocument.Parse(JsonSerializer.Serialize(createPayload));
        var expectedCreateFields = createPayloadDoc.RootElement.EnumerateObject().Select(p => p.Name).ToArray();

        createDetail.Diff!.Select(d => d.Field).Should().BeEquivalentTo(expectedCreateFields);
        createDetail.Diff.Should().OnlyContain(d =>
            d.ChangeType == "added" &&
            !d.Before.HasValue &&
            d.After.HasValue);

        // Approve create revision so live row exists
        (await reviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{createRev.RevisionId}/approve", new { comments = "Publish v1" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        Guid liveEntityId;
        using (var idScope = _factory.Services.CreateScope())
        {
            var idDb = idScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            liveEntityId = (await idDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == createRev.RevisionId)).EntityId!.Value;
        }

        // 2. Partial update revision with 1 unchanged field and 1 changed field
        var updateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/content/{type}/{liveEntityId}",
            ContentTypeTestMatrix.BuildDiffUpdatePayload(type, createToken, updateToken));
        updateResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var updateRev = await updateResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var updateDetail = await reviewerClient.GetFromJsonAsync<RevisionDetailDto>(
            $"/api/v1/review/revisions/{updateRev!.RevisionId}", TestJson.Options);
        updateDetail.Should().NotBeNull();
        updateDetail!.Diff.Should().NotBeNull();

        var (changedField, expectedBefore) = ContentTypeTestMatrix.ExpectedDiffChangedField(type, createToken);
        var expectedAfter = ContentTypeTestMatrix.ExpectedUpdateHeadline(type, updateToken);

        var diffEntry = updateDetail.Diff!.Should().ContainSingle().Subject;
        diffEntry.Field.Should().Be(changedField);
        diffEntry.ChangeType.Should().Be("changed");
        diffEntry.Before.Should().NotBeNull();
        diffEntry.Before!.Value.GetString().Should().Be(expectedBefore);
        diffEntry.After.Should().NotBeNull();
        diffEntry.After!.Value.GetString().Should().Be(expectedAfter);
    }
}

