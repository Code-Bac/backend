using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Admin;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ReviewerAdminTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReviewerAdminTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Promote_AssignsRole()
    {
        Guid adminId;
        Guid candidateId;
        var candidateEmail = $"e14cand_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e14prom");

            var appUser = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = candidateEmail,
                Email = candidateEmail,
                FullName = "Candidate Reviewer",
                EmailConfirmed = true
            };
            (await userManager.CreateAsync(appUser, password)).Succeeded.Should().BeTrue();
            (await userManager.AddToRoleAsync(appUser, nameof(UserRole.Student))).Succeeded.Should().BeTrue();

            db.Users.Add(new User
            {
                Id = appUser.Id,
                FullName = appUser.FullName,
                Email = candidateEmail,
                Role = UserRole.Student,
                EmailVerified = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            candidateId = appUser.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var promoteResp = await adminClient.PostAsync($"/api/v1/admin/users/{candidateId}/promote-reviewer", null);
        promoteResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var promotedDto = await promoteResp.Content.ReadFromJsonAsync<AdminUserDto>(TestJson.Options);
        promotedDto!.UserId.Should().Be(candidateId);
        promotedDto.Role.Should().Be("reviewer");

        // Login reflects new reviewer role
        var anonClient = _factory.CreateClient();
        var loginResp = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email = candidateEmail, password });
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var auth = await loginResp.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        auth!.User.Role.Should().Be("reviewer");

        // Provision brand-new reviewer via POST /api/v1/admin/reviewers
        var reviewerEmail = $"e14newrev_{Guid.NewGuid():N}@codebac.test";
        var createRevResp = await adminClient.PostAsJsonAsync("/api/v1/admin/reviewers", new CreateReviewerRequest(
            "Provisioned Reviewer",
            reviewerEmail,
            password));
        createRevResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdRev = await createRevResp.Content.ReadFromJsonAsync<ReviewerAccountDto>(TestJson.Options);
        createdRev!.Email.Should().Be(reviewerEmail);
        createdRev.Role.Should().Be("reviewer");
        createdRev.IsActive.Should().BeTrue();

        var revLoginResp = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email = reviewerEmail, password });
        revLoginResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var revAuth = await revLoginResp.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        revAuth!.User.Role.Should().Be("reviewer");

        // Duplicate email rejected with 409 EMAIL_ALREADY_REGISTERED
        var dupResp = await adminClient.PostAsJsonAsync("/api/v1/admin/reviewers", new CreateReviewerRequest(
            "Dup Reviewer",
            reviewerEmail,
            password));
        dupResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var errDoc = JsonDocument.Parse(await dupResp.Content.ReadAsStringAsync());
        errDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.EmailAlreadyRegistered);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "USER_PROMOTED_TO_REVIEWER"))
            .Should().Be(1);
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "REVIEWER_CREATED"))
            .Should().Be(1);
    }

    [Fact]
    public async Task DuplicatePromotion_Idempotent()
    {
        Guid adminId;
        Guid userId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e14dup");
            userId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Student, "e14dup");
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        var first = await adminClient.PostAsync($"/api/v1/admin/users/{userId}/promote-reviewer", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await adminClient.PostAsync($"/api/v1/admin/users/{userId}/promote-reviewer", null);
        second.StatusCode.Should().Be(HttpStatusCode.OK);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "USER_PROMOTED_TO_REVIEWER"))
            .Should().Be(1);
    }

    [Fact]
    public async Task ReviewerCannotEditContent()
    {
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e14rev");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");

        (await reviewerClient.GetAsync("/api/v1/review/revisions")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await reviewerClient.GetAsync("/api/v1/admin/content/lesson")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await reviewerClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, "rev_forbid")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await reviewerClient.PutAsJsonAsync(
            $"/api/v1/admin/content/lesson/{prereqs.LessonId}",
            ContentTypeTestMatrix.BuildUpdatePayload("lesson", "rev_forbid")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await reviewerClient.DeleteAsync($"/api/v1/admin/content/lesson/{prereqs.LessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AdminOnly()
    {
        var targetId = Guid.NewGuid();
        foreach (var role in new[] { "student", "reviewer" })
        {
            var client = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role);
            (await client.GetAsync("/api/v1/admin/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsync($"/api/v1/admin/users/{targetId}/suspend", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsync($"/api/v1/admin/users/{targetId}/ban", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsync($"/api/v1/admin/users/{targetId}/reactivate", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsync($"/api/v1/admin/users/{targetId}/promote-reviewer", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsJsonAsync("/api/v1/admin/reviewers", new CreateReviewerRequest("R", "r@codebac.test", "SecurePassword123!")))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }
}

