using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AuditLogTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AuditLogTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Pagination()
    {
        Guid adminId;
        Guid unitId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e13pg");
            var prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
            unitId = prereqs.UnitId;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        for (var i = 1; i <= 5; i++)
        {
            var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
            {
                unitId,
                titleAr = $"درس تدقيق {i}",
                titleEn = $"Audit Lesson {i}"
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var page1 = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={adminId}&page=1&pageSize=2", TestJson.Options);
        var page2 = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={adminId}&page=2&pageSize=2", TestJson.Options);

        page1.Should().NotBeNull();
        page1!.Page.Should().Be(1);
        page1.PageSize.Should().Be(2);
        page1.TotalCount.Should().Be(5);
        page1.Items.Should().HaveCount(2);

        page2.Should().NotBeNull();
        page2!.Items.Should().HaveCount(2);
        page2.Items.Select(x => x.LogId).Should().NotIntersectWith(page1.Items.Select(x => x.LogId));

        var allPage1Timestamps = page1.Items.Concat(page2.Items).Select(x => x.CreatedAt).ToList();
        allPage1Timestamps.Should().BeInDescendingOrder();

        // Envelope validation matches A6 contract
        (await adminClient.GetAsync("/api/v1/admin/audit-log?pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ActionCoverage()
    {
        Guid adminId;
        Guid reviewerId;
        Guid targetStudentId;
        Guid postId;
        Guid answerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e13cov");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e13cov");
            targetStudentId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Student, "e13cov");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);

            var post = new CommunityPost
            {
                Id = Guid.NewGuid(),
                UserId = targetStudentId,
                Title = "Audit test post",
                Content = "Post body",
                CreatedAt = DateTime.UtcNow
            };
            var answer = new CommunityAnswer
            {
                Id = Guid.NewGuid(),
                PostId = post.Id,
                UserId = targetStudentId,
                Content = "Audit test answer",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);
            db.CommunityAnswers.Add(answer);
            await db.SaveChangesAsync();
            postId = post.Id;
            answerId = answer.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var token = $"e13cov_{Guid.NewGuid():N}";

        // 1. CONTENT_REVISION_CREATED (draft)
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson?draft=true",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        // 2. REVISION_SUBMITTED
        (await adminClient.PostAsync($"/api/v1/admin/revisions/{rev!.RevisionId}/submit", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. REVISION_CHANGES_REQUESTED
        (await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev.RevisionId}/request-changes",
            new { comments = "Fix title" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 4. REVISION_RESUBMITTED
        (await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/revisions/{rev.RevisionId}",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, $"{token}_v2")))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. REVISION_APPROVED (captures live lesson id via admin list)
        (await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev.RevisionId}/approve",
            new { comments = "Looks good" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detail = await reviewerClient.GetFromJsonAsync<RevisionDetailDto>(
            $"/api/v1/review/revisions/{rev.RevisionId}", TestJson.Options);
        var lessonId = detail!.EntityId!.Value;

        // 6. CONTENT_REVISION_UPDATED
        (await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/content/lesson/{lessonId}",
            ContentTypeTestMatrix.BuildUpdatePayload("lesson", token)))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        // 7. CONTENT_SOFT_DELETED
        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 8. CONTENT_RESTORED
        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 9. COMMUNITY_ANSWER_DELETED
        (await adminClient.DeleteAsync($"/api/v1/community/answers/{answerId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 10. COMMUNITY_POST_DELETED
        (await adminClient.DeleteAsync($"/api/v1/admin/community/posts/{postId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 11. USER_SUSPENDED & 12. USER_ACTIVATED
        (await adminClient.PatchAsJsonAsync($"/api/v1/admin/users/{targetStudentId}/status", new { isActive = false }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await adminClient.PatchAsJsonAsync($"/api/v1/admin/users/{targetStudentId}/status", new { isActive = true }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 13. AI_QUESTIONS_GENERATED
        (await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-questions", new { lessonId, count = 2 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var adminLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={adminId}&pageSize=100", TestJson.Options);
        var reviewerLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={reviewerId}&pageSize=100", TestJson.Options);

        var allActions = adminLogs!.Items.Select(x => x.Action)
            .Concat(reviewerLogs!.Items.Select(x => x.Action))
            .ToHashSet(StringComparer.Ordinal);

        allActions.Should().Contain([
            "CONTENT_REVISION_CREATED",
            "REVISION_SUBMITTED",
            "REVISION_CHANGES_REQUESTED",
            "REVISION_RESUBMITTED",
            "REVISION_APPROVED",
            "CONTENT_REVISION_UPDATED",
            "CONTENT_SOFT_DELETED",
            "CONTENT_RESTORED",
            "COMMUNITY_ANSWER_DELETED",
            "COMMUNITY_POST_DELETED",
            "USER_SUSPENDED",
            "USER_ACTIVATED",
            "AI_QUESTIONS_GENERATED"
        ]);

        var filtered = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?action=CONTENT_RESTORED&userId={adminId}", TestJson.Options);
        filtered!.Items.Should().ContainSingle(x => x.Action == "CONTENT_RESTORED");

        var filteredLower = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?action=content_restored&userId={adminId}", TestJson.Options);
        filteredLower!.Items.Should().ContainSingle(x => x.Action == "CONTENT_RESTORED");
    }

    [Fact]
    public async Task CorrelationPresent()
    {
        Guid adminId;
        Guid reviewerId;
        Guid targetStudentId;
        Guid postId;
        Guid answerId;
        Guid legacyUserId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e13corr");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e13corr");
            targetStudentId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Student, "e13corr");
            legacyUserId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e13leg");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);

            var post = new CommunityPost
            {
                Id = Guid.NewGuid(),
                UserId = targetStudentId,
                Title = "Correlation post",
                Content = "Body",
                CreatedAt = DateTime.UtcNow
            };
            var answer = new CommunityAnswer
            {
                Id = Guid.NewGuid(),
                PostId = post.Id,
                UserId = targetStudentId,
                Content = "Correlation answer",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);
            db.CommunityAnswers.Add(answer);
            db.AuditLogs.AddRange(
                new AuditLog { UserId = legacyUserId, Action = "LEGACY_PLAIN", Details = "target=abc", CreatedAt = DateTime.UtcNow },
                new AuditLog { UserId = legacyUserId, Action = "LEGACY_MALFORMED", Details = "{broken", CreatedAt = DateTime.UtcNow.AddSeconds(1) });
            await db.SaveChangesAsync();
            postId = post.Id;
            answerId = answer.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");

        var cidCreate = $"corr-create-{Guid.NewGuid():N}";
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/content/lesson")
        {
            Content = JsonContent.Create(ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, cidCreate))
        };
        createReq.Headers.Add("X-Correlation-Id", cidCreate);
        var createResp = await adminClient.SendAsync(createReq);
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var cidApprove = $"corr-approve-{Guid.NewGuid():N}";
        using var approveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/review/revisions/{rev!.RevisionId}/approve")
        {
            Content = JsonContent.Create(new { comments = "Ok" })
        };
        approveReq.Headers.Add("X-Correlation-Id", cidApprove);
        (await reviewerClient.SendAsync(approveReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var cidSuspend = $"corr-suspend-{Guid.NewGuid():N}";
        using var suspendReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/admin/users/{targetStudentId}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        suspendReq.Headers.Add("X-Correlation-Id", cidSuspend);
        (await adminClient.SendAsync(suspendReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var cidAnswer = $"corr-answer-{Guid.NewGuid():N}";
        using var answerReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/community/answers/{answerId}");
        answerReq.Headers.Add("X-Correlation-Id", cidAnswer);
        (await adminClient.SendAsync(answerReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var cidPost = $"corr-post-{Guid.NewGuid():N}";
        using var postReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/admin/community/posts/{postId}");
        postReq.Headers.Add("X-Correlation-Id", cidPost);
        (await adminClient.SendAsync(postReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var cidAi = $"corr-ai-{Guid.NewGuid():N}";
        using var aiReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/ai/generate-questions")
        {
            Content = JsonContent.Create(new { lessonId = prereqs.LessonId, count = 1 })
        };
        aiReq.Headers.Add("X-Correlation-Id", cidAi);
        (await adminClient.SendAsync(aiReq)).StatusCode.Should().Be(HttpStatusCode.OK);

        var adminLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={adminId}&pageSize=50", TestJson.Options);
        var reviewerLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={reviewerId}&pageSize=50", TestJson.Options);
        var legacyLogs = await adminClient.GetFromJsonAsync<PagedResult<AuditLogDto>>(
            $"/api/v1/admin/audit-log?userId={legacyUserId}&pageSize=10", TestJson.Options);

        adminLogs!.Items.Single(x => x.Action == "CONTENT_REVISION_CREATED").CorrelationId.Should().Be(cidCreate);
        adminLogs.Items.Single(x => x.Action == "USER_SUSPENDED").CorrelationId.Should().Be(cidSuspend);
        adminLogs.Items.Single(x => x.Action == "COMMUNITY_ANSWER_DELETED").CorrelationId.Should().Be(cidAnswer);
        adminLogs.Items.Single(x => x.Action == "COMMUNITY_POST_DELETED").CorrelationId.Should().Be(cidPost);
        adminLogs.Items.Single(x => x.Action == "AI_QUESTIONS_GENERATED").CorrelationId.Should().Be(cidAi);
        reviewerLogs!.Items.Single(x => x.Action == "REVISION_APPROVED").CorrelationId.Should().Be(cidApprove);

        legacyLogs!.Items.Should().HaveCount(2);
        legacyLogs.Items.Should().OnlyContain(x => x.CorrelationId == null);
    }

    [Fact]
    public async Task AdminOnly()
    {
        var studentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "student");
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "parent");
        var reviewerClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "reviewer");

        (await studentClient.GetAsync("/api/v1/admin/audit-log")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await parentClient.GetAsync("/api/v1/admin/audit-log")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reviewerClient.GetAsync("/api/v1/admin/audit-log")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

