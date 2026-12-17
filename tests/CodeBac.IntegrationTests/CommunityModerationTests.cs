using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Community;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class CommunityModerationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CommunityModerationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdminOnly()
    {
        Guid adminId;
        Guid studentId;
        Guid parentId;
        Guid answerId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            studentId = await SeedUserAsync(db, UserRole.Student);
            parentId = await SeedUserAsync(db, UserRole.Parent);

            var post = new CommunityPost
            {
                UserId = studentId,
                Title = "Moderation admin-only test post",
                Content = "Post created to verify admin moderation role enforcement.",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);

            var answer = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = studentId,
                Content = "Answer to be moderated by admin.",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityAnswers.Add(answer);
            await db.SaveChangesAsync();
            answerId = answer.Id;
        }

        var studentClient = _factory.CreateAuthenticatedClient(studentId, role: "student");
        (await studentClient.DeleteAsync($"/api/v1/community/answers/{answerId}"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var parentClient = _factory.CreateAuthenticatedClient(parentId, role: "parent");
        (await parentClient.DeleteAsync($"/api/v1/community/answers/{answerId}"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, role: "admin");
        var resp = await adminClient.DeleteAsync($"/api/v1/community/answers/{answerId}");
        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Missing_Returns404()
    {
        Guid adminId;
        Guid answerId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            var studentId = await SeedUserAsync(db, UserRole.Student);

            var post = new CommunityPost
            {
                UserId = studentId,
                Title = "Moderation missing answer test",
                Content = "Post created for missing / repeat delete checks.",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);

            var answer = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = studentId,
                Content = "Answer deleted once.",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityAnswers.Add(answer);
            await db.SaveChangesAsync();
            answerId = answer.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, role: "admin");

        (await adminClient.DeleteAsync($"/api/v1/community/answers/{Guid.NewGuid()}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await adminClient.DeleteAsync($"/api/v1/community/answers/{answerId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Deleting an already soft-deleted answer returns 404
        (await adminClient.DeleteAsync($"/api/v1/community/answers/{answerId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SoftDeleted_IsHidden()
    {
        Guid adminId;
        Guid studentId;
        Guid lessonId;
        Guid postId;
        Guid bestAnswerId;
        Guid keptAnswerId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            studentId = await SeedUserAsync(db, UserRole.Student);
            lessonId = await SeedLessonAsync(db);

            var post = new CommunityPost
            {
                UserId = studentId,
                LessonId = lessonId,
                Title = "Moderation soft delete visibility",
                Content = "Verify deleted best answer disappears from detail and list endpoints.",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);

            var best = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = studentId,
                Content = "Moderated answer that was marked best",
                IsBestAnswer = true,
                CreatedAt = DateTime.UtcNow.AddMinutes(-5)
            };
            var kept = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = studentId,
                Content = "Kept answer",
                IsBestAnswer = false,
                CreatedAt = DateTime.UtcNow.AddMinutes(-1)
            };

            db.CommunityAnswers.AddRange(best, kept);
            await db.SaveChangesAsync();

            postId = post.Id;
            bestAnswerId = best.Id;
            keptAnswerId = kept.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, role: "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/community/answers/{bestAnswerId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var studentClient = _factory.CreateAuthenticatedClient(studentId, role: "student");
        var detail = await studentClient.GetFromJsonAsync<PostDetailDto>(
            $"/api/v1/community/posts/{postId}",
            TestJson.Options);
        detail.Should().NotBeNull();
        detail!.AnswerCount.Should().Be(1);
        detail.BestAnswerId.Should().BeNull();
        detail.Answers.TotalCount.Should().Be(1);
        detail.Answers.Items.Select(a => a.Id).Should().Equal(keptAnswerId);

        var list = await studentClient.GetFromJsonAsync<PagedResult<PostSummaryDto>>(
            $"/api/v1/community/posts?lessonId={lessonId}",
            TestJson.Options);
        var summary = list!.Items.Single(p => p.Id == postId);
        summary.AnswerCount.Should().Be(1);
        summary.BestAnswerId.Should().BeNull();

        // DB row remains preserved with soft-delete metadata and cleared IsBestAnswer
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var row = await db.CommunityAnswers
                .IgnoreQueryFilters()
                .AsNoTracking()
                .SingleAsync(a => a.Id == bestAnswerId);

            row.IsDeleted.Should().BeTrue();
            row.DeletedAt.Should().NotBeNull();
            row.DeletedBy.Should().Be(adminId);
            row.IsBestAnswer.Should().BeFalse();
        }
    }

    [Fact]
    public async Task AuditRow_IsWritten()
    {
        Guid adminId;
        Guid postId;
        Guid answerId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            var studentId = await SeedUserAsync(db, UserRole.Student);

            var post = new CommunityPost
            {
                UserId = studentId,
                Title = "Moderation audit verification",
                Content = "Verify deleting an answer writes a matching AUDIT_LOGS row.",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);

            var answer = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = studentId,
                Content = "Inappropriate answer",
                CreatedAt = DateTime.UtcNow
            };
            db.CommunityAnswers.Add(answer);
            await db.SaveChangesAsync();

            postId = post.Id;
            answerId = answer.Id;
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, role: "admin");
        var resp = await adminClient.DeleteAsync($"/api/v1/community/answers/{answerId}");
        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var audit = await db.AuditLogs
                .AsNoTracking()
                .SingleOrDefaultAsync(l =>
                    l.UserId == adminId &&
                    l.Action == "COMMUNITY_ANSWER_DELETED" &&
                    l.Details != null &&
                    l.Details.Contains(answerId.ToString()));

            audit.Should().NotBeNull();
            audit!.Details.Should().Contain(postId.ToString());
        }
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c12_{id:N}@codebac.test",
            Role = role,
            FullName = $"C12 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SeedLessonAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"C12 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson.Id;
    }
}

