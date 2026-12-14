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
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Handbook Module 13: community posts, answers and best-answer marking.
/// </summary>
public class CommunityIntegrationTests : IClassFixture<TestWebApplicationFactory>, IDisposable
{
    private readonly TestWebApplicationFactory _factory;
    private readonly List<IServiceScope> _scopes = [];

    public CommunityIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    public void Dispose()
    {
        foreach (var scope in _scopes)
            scope.Dispose();
    }

    private static async Task<Guid> CreateUserAsync(CodeBacDbContext db, UserRole role = UserRole.Student)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"community_{id:N}@codebac.org",
            Role = role,
            FullName = $"Community User {id:N}",
            CreatedAt = DateTime.UtcNow
        });
        if (role == UserRole.Student)
        {
            db.StudentProfiles.Add(new StudentProfile
            {
                StudentId = id,
                TotalPoints = 0,
                CreatedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Lesson> CreateLessonAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"Community Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }

    private static async Task<CommunityPost> AddPostAsync(
        CodeBacDbContext db, Guid authorId, Guid? lessonId = null,
        string? title = null, DateTime? createdAt = null)
    {
        var post = new CommunityPost
        {
            UserId = authorId,
            LessonId = lessonId,
            Title = title ?? $"Question {Guid.NewGuid():N}",
            Content = $"Community post content {Guid.NewGuid():N}",
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.CommunityPosts.Add(post);
        await db.SaveChangesAsync();
        return post;
    }

    private static async Task<CommunityAnswer> AddAnswerAsync(
        CodeBacDbContext db, Guid postId, Guid authorId)
    {
        var answer = new CommunityAnswer
        {
            PostId = postId,
            UserId = authorId,
            Content = $"Suggested answer {Guid.NewGuid():N}",
            CreatedAt = DateTime.UtcNow
        };
        db.CommunityAnswers.Add(answer);
        await db.SaveChangesAsync();
        return answer;
    }

    // ── Listing ────────────────────────────────────────────────────────

    [Fact]
    public async Task Posts_ListNewestFirst_WithAuthorAndAnswerCount()
    {
        await using var db = GetDbContext();
        var authorId = await CreateUserAsync(db);
        var lesson = await CreateLessonAsync(db);
        var older = await AddPostAsync(db, authorId, lesson.Id, "Older question", DateTime.UtcNow.AddMinutes(-5));
        var newer = await AddPostAsync(db, authorId, lesson.Id, "Newer question", DateTime.UtcNow.AddMinutes(-1));
        await AddAnswerAsync(db, older.Id, authorId);

        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());
        var response = await client.GetAsync($"/api/v1/community/posts?lessonId={lesson.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var paged = await response.Content.ReadFromJsonAsync<PagedResult<PostSummaryDto>>(TestJson.Options);
        paged.Should().NotBeNull();

        var ours = paged!.Items.Where(p => p.Id == older.Id || p.Id == newer.Id).ToList();
        ours.Should().HaveCount(2);
        ours[0].Id.Should().Be(newer.Id, "newest posts come first");
        ours[1].Id.Should().Be(older.Id);

        var olderEntry = ours.Single(p => p.Id == older.Id);
        olderEntry.AnswerCount.Should().Be(1);
        olderEntry.AuthorId.Should().Be(authorId);
        olderEntry.AuthorName.Should().NotBeNullOrWhiteSpace();
        olderEntry.BestAnswerId.Should().BeNull();
    }

    [Fact]
    public async Task Posts_ListFiltersByLesson()
    {
        await using var db = GetDbContext();
        var authorId = await CreateUserAsync(db);
        var lessonA = await CreateLessonAsync(db);
        var lessonB = await CreateLessonAsync(db);
        var postA = await AddPostAsync(db, authorId, lessonA.Id);
        var postB = await AddPostAsync(db, authorId, lessonB.Id);

        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());
        var response = await client.GetAsync($"/api/v1/community/posts?lessonId={lessonA.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var paged = await response.Content.ReadFromJsonAsync<PagedResult<PostSummaryDto>>(TestJson.Options);

        paged!.Items.Should().Contain(p => p.Id == postA.Id);
        paged.Items.Should().NotContain(p => p.Id == postB.Id);
    }

    [Fact]
    public async Task Posts_ListRejectsInvalidPaginationAndAboveCapPageSize()
    {
        await using var db = GetDbContext();
        var authorId = await CreateUserAsync(db);
        await AddPostAsync(db, authorId);

        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());

        var zero = await client.GetAsync("/api/v1/community/posts?page=1&pageSize=0");
        zero.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await zero.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.ValidationError);

        var huge = await client.GetAsync("/api/v1/community/posts?page=1&pageSize=101");
        huge.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await huge.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.ValidationError);

        var atCap = await client.GetAsync("/api/v1/community/posts?page=1&pageSize=100");
        atCap.StatusCode.Should().Be(HttpStatusCode.OK);
        var paged = await atCap.Content.ReadFromJsonAsync<PagedResult<PostSummaryDto>>(TestJson.Options);
        paged!.PageSize.Should().Be(100);
    }

    // ── Creating posts ─────────────────────────────────────────────────

    [Fact]
    public async Task CreatePost_Returns201_AndPersistsAuthorAndLesson()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db);
        var lesson = await CreateLessonAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsJsonAsync(
            "/api/v1/community/posts",
            new CreatePostRequest("How do loops work?", "I do not understand while loops yet.", lesson.Id),
            TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<PostDto>(TestJson.Options);
        created.Should().NotBeNull();
        created!.Title.Should().Be("How do loops work?");
        created.AuthorId.Should().Be(studentId);
        created.LessonId.Should().Be(lesson.Id);

        var saved = await db.CommunityPosts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == created.Id);
        saved.Should().NotBeNull();
        saved!.Content.Should().Be("I do not understand while loops yet.");
    }

    [Fact]
    public async Task CreatePost_UnknownLesson_Returns404()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsJsonAsync(
            "/api/v1/community/posts",
            new CreatePostRequest("Valid question title", "Valid question content for the post.", Guid.NewGuid()),
            TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreatePost_InvalidPayload_Returns400()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsJsonAsync(
            "/api/v1/community/posts",
            new CreatePostRequest("Hi", "too short", null),
            TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreatePost_AsParent_Returns403()
    {
        await using var db = GetDbContext();
        var parentId = await CreateUserAsync(db, UserRole.Parent);

        var client = _factory.CreateAuthenticatedClient(parentId, role: "parent");
        var response = await client.PostAsJsonAsync(
            "/api/v1/community/posts",
            new CreatePostRequest("Parent question title", "Parents should not create community posts.", null),
            TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── Answers ────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateAnswer_Returns201_AndIncrementsListCount()
    {
        await using var db = GetDbContext();
        var authorId = await CreateUserAsync(db);
        var answererId = await CreateUserAsync(db);
        var post = await AddPostAsync(db, authorId);

        var client = _factory.CreateAuthenticatedClient(answererId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/community/posts/{post.Id}/answers",
            new CreateAnswerRequest("Try counting down from ten with a for loop."),
            TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<AnswerDto>(TestJson.Options);
        created.Should().NotBeNull();
        created!.PostId.Should().Be(post.Id);
        created.AuthorId.Should().Be(answererId);
        created.IsBestAnswer.Should().BeFalse();
        created.AuthorName.Should().NotBeNullOrWhiteSpace();

        var board = await client.GetFromJsonAsync<PagedResult<PostSummaryDto>>(
            $"/api/v1/community/posts?lessonId={post.LessonId}", TestJson.Options);
        board!.Items.Single(p => p.Id == post.Id).AnswerCount.Should().Be(1);
    }

    [Fact]
    public async Task CreateAnswer_MissingPost_Returns404()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/community/posts/{Guid.NewGuid()}/answers",
            new CreateAnswerRequest("This post does not exist."),
            TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Best answer ────────────────────────────────────────────────────

    [Fact]
    public async Task MarkBest_ByPostAuthor_MovesFlagToLatestChoice()
    {
        await using var db = GetDbContext();
        var authorId = await CreateUserAsync(db);
        var answererId = await CreateUserAsync(db);
        var post = await AddPostAsync(db, authorId);
        var first = await AddAnswerAsync(db, post.Id, answererId);
        var second = await AddAnswerAsync(db, post.Id, answererId);

        var client = _factory.CreateAuthenticatedClient(authorId);

        var firstCall = await client.PatchAsync($"/api/v1/community/answers/{first.Id}/best", null);
        firstCall.StatusCode.Should().Be(HttpStatusCode.OK);

        var secondCall = await client.PatchAsync($"/api/v1/community/answers/{second.Id}/best", null);
        secondCall.StatusCode.Should().Be(HttpStatusCode.OK);

        db.ChangeTracker.Clear();
        var flags = await db.CommunityAnswers
            .AsNoTracking()
            .Where(a => a.PostId == post.Id)
            .ToDictionaryAsync(a => a.Id, a => a.IsBestAnswer);

        flags[first.Id].Should().BeFalse("only one answer can be best");
        flags[second.Id].Should().BeTrue();

        var board = await client.GetFromJsonAsync<PagedResult<PostSummaryDto>>(
            $"/api/v1/community/posts?lessonId={post.LessonId}", TestJson.Options);
        board!.Items.Single(p => p.Id == post.Id).BestAnswerId.Should().Be(second.Id);
    }

    [Fact]
    public async Task MarkBest_ByNonAuthor_Returns403()
    {
        await using var db = GetDbContext();
        var authorId = await CreateUserAsync(db);
        var strangerId = await CreateUserAsync(db);
        var post = await AddPostAsync(db, authorId);
        var answer = await AddAnswerAsync(db, post.Id, strangerId);

        var client = _factory.CreateAuthenticatedClient(strangerId);
        var response = await client.PatchAsync($"/api/v1/community/answers/{answer.Id}/best", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task MarkBest_MissingAnswer_Returns404()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PatchAsync($"/api/v1/community/answers/{Guid.NewGuid()}/best", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
