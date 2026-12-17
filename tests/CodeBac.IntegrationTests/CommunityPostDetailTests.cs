using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Community;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class CommunityPostDetailTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CommunityPostDetailTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NotFound()
    {
        var client = _factory.CreateAuthenticatedClient();
        var resp = await client.GetAsync($"/api/v1/community/posts/{Guid.NewGuid()}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BestAnswerPinned()
    {
        Guid postId;
        Guid firstAnswerId;
        Guid secondAnswerId;
        Guid thirdBestAnswerId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var authorId = await SeedUserAsync(db);
            var responderId = await SeedUserAsync(db);

            var post = new CommunityPost
            {
                UserId = authorId,
                Title = "How do loops work in Python?",
                Content = "I need help understanding for-loops and ranges.",
                CreatedAt = DateTime.UtcNow.AddHours(-2)
            };
            db.CommunityPosts.Add(post);

            var t0 = DateTime.UtcNow.AddMinutes(-30);
            var a1 = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = responderId,
                Content = "First chronological answer",
                IsBestAnswer = false,
                CreatedAt = t0
            };
            var a2 = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = responderId,
                Content = "Second chronological answer",
                IsBestAnswer = false,
                CreatedAt = t0.AddMinutes(5)
            };
            var a3 = new CommunityAnswer
            {
                PostId = post.Id,
                UserId = responderId,
                Content = "Newest answer marked as best",
                IsBestAnswer = true,
                CreatedAt = t0.AddMinutes(10)
            };

            db.CommunityAnswers.AddRange(a1, a2, a3);
            await db.SaveChangesAsync();

            postId = post.Id;
            firstAnswerId = a1.Id;
            secondAnswerId = a2.Id;
            thirdBestAnswerId = a3.Id;
        }

        var client = _factory.CreateAuthenticatedClient();
        var resp = await client.GetAsync($"/api/v1/community/posts/{postId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var detail = await resp.Content.ReadFromJsonAsync<PostDetailDto>(TestJson.Options);
        detail.Should().NotBeNull();
        detail!.Id.Should().Be(postId);
        detail.BestAnswerId.Should().Be(thirdBestAnswerId);
        detail.AnswerCount.Should().Be(3);
        detail.Answers.TotalCount.Should().Be(3);
        detail.Answers.Items.Select(a => a.Id).Should().Equal(thirdBestAnswerId, firstAnswerId, secondAnswerId);
        detail.Answers.Items[0].IsBestAnswer.Should().BeTrue();

        // Any authenticated role (e.g., parent/admin) can read community post details
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "parent");
        (await parentClient.GetAsync($"/api/v1/community/posts/{postId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DeletedPost_Returns404()
    {
        Guid deletedPostId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var authorId = await SeedUserAsync(db);
            var post = new CommunityPost
            {
                UserId = authorId,
                Title = "Soft-deleted question",
                Content = "This post was soft-deleted and must not be visible.",
                CreatedAt = DateTime.UtcNow.AddHours(-1),
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow
            };
            db.CommunityPosts.Add(post);
            await db.SaveChangesAsync();
            deletedPostId = post.Id;
        }

        var client = _factory.CreateAuthenticatedClient();
        var resp = await client.GetAsync($"/api/v1/community/posts/{deletedPostId}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ChronologicalAnswers()
    {
        Guid postId;
        var expectedOrderedIds = new List<Guid>();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var authorId = await SeedUserAsync(db);
            var responderId = await SeedUserAsync(db);

            var post = new CommunityPost
            {
                UserId = authorId,
                Title = "Long thread pagination test",
                Content = "Testing chronological answer ordering and pagination.",
                CreatedAt = DateTime.UtcNow.AddHours(-2)
            };
            db.CommunityPosts.Add(post);

            var baseTime = DateTime.UtcNow.AddMinutes(-50);
            for (var i = 0; i < 5; i++)
            {
                var ans = new CommunityAnswer
                {
                    PostId = post.Id,
                    UserId = responderId,
                    Content = $"Answer #{i + 1}",
                    IsBestAnswer = false,
                    CreatedAt = baseTime.AddMinutes(i * 2)
                };
                db.CommunityAnswers.Add(ans);
                expectedOrderedIds.Add(ans.Id);
            }

            // Soft-deleted answer must be excluded from both items and total count
            db.CommunityAnswers.Add(new CommunityAnswer
            {
                PostId = post.Id,
                UserId = responderId,
                Content = "Hidden deleted answer",
                IsBestAnswer = true,
                CreatedAt = baseTime.AddMinutes(1),
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow
            });

            await db.SaveChangesAsync();
            postId = post.Id;
        }

        var client = _factory.CreateAuthenticatedClient();

        var page1Resp = await client.GetAsync($"/api/v1/community/posts/{postId}?page=1&pageSize=2");
        page1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var page1 = await page1Resp.Content.ReadFromJsonAsync<PostDetailDto>(TestJson.Options);
        page1!.AnswerCount.Should().Be(5);
        page1.BestAnswerId.Should().BeNull();
        page1.Answers.TotalCount.Should().Be(5);
        page1.Answers.Page.Should().Be(1);
        page1.Answers.PageSize.Should().Be(2);
        page1.Answers.HasNextPage.Should().BeTrue();
        page1.Answers.Items.Select(a => a.Id).Should().Equal(expectedOrderedIds[0], expectedOrderedIds[1]);

        var page2Resp = await client.GetAsync($"/api/v1/community/posts/{postId}?page=2&pageSize=2");
        page2Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var page2 = await page2Resp.Content.ReadFromJsonAsync<PostDetailDto>(TestJson.Options);
        page2!.Answers.Items.Select(a => a.Id).Should().Equal(expectedOrderedIds[2], expectedOrderedIds[3]);

        // Invalid pagination returns 400
        (await client.GetAsync($"/api/v1/community/posts/{postId}?page=1&pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c11_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C11 User {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }
}

