using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Community;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

/// <summary>
/// Peer Q&amp;A tied to curriculum lessons (handbook Module 13). Reads are open to every
/// authenticated role; writes are student-only and rate limited.
/// </summary>
[ApiController]
[Route("api/v1/community")]
[Authorize]
public class CommunityController : ControllerBase
{
    private static readonly JsonSerializerOptions AuditJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _timeProvider;

    public CommunityController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        TimeProvider timeProvider)
    {
        _db = db;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    private Guid StudentId => _currentUser.UserId == Guid.Empty
        ? throw new ForbiddenException("Invalid student identity.")
        : _currentUser.UserId;

    // GET /api/v1/community/posts?lessonId=&page=1&pageSize=20
    [HttpGet("posts")]
    public async Task<ActionResult<PagedResult<PostSummaryDto>>> GetPosts(
        [FromQuery] Guid? lessonId = null,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.CommunityPosts.AsNoTracking();
        if (lessonId.HasValue)
        {
            query = query.Where(p => p.LessonId == lessonId.Value);
        }

        var posts = await query
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .Select(p => new PostSummaryDto(
                p.Id,
                p.Title,
                p.Content,
                p.LessonId,
                p.UserId,
                p.User.FullName,
                p.Answers.Count,
                p.Answers
                    .Where(a => a.IsBestAnswer)
                    .Select(a => (Guid?)a.Id)
                    .FirstOrDefault(),
                p.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(posts);
    }

    // GET /api/v1/community/posts/{id}?page=1&pageSize=20
    [HttpGet("posts/{id:guid}")]
    public async Task<ActionResult<PostDetailDto>> GetPostDetail(
        Guid id,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var post = await _db.CommunityPosts
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new
            {
                p.Id,
                p.Title,
                p.Content,
                p.LessonId,
                p.UserId,
                AuthorName = p.User.FullName,
                BestAnswerId = p.Answers
                    .Where(a => a.IsBestAnswer)
                    .Select(a => (Guid?)a.Id)
                    .FirstOrDefault(),
                p.CreatedAt,
                p.UpdatedAt
            })
            .FirstOrDefaultAsync(ct);

        if (post is null)
        {
            throw new NotFoundException("Post", id);
        }

        var answers = await _db.CommunityAnswers
            .AsNoTracking()
            .Where(a => a.PostId == id)
            .OrderByDescending(a => a.IsBestAnswer)
            .ThenBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .Select(a => new AnswerDto(
                a.Id,
                a.PostId,
                a.UserId,
                a.User.FullName,
                a.Content,
                a.IsBestAnswer,
                a.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(new PostDetailDto(
            post.Id,
            post.Title,
            post.Content,
            post.LessonId,
            post.UserId,
            post.AuthorName,
            answers.TotalCount,
            post.BestAnswerId,
            post.CreatedAt,
            post.UpdatedAt,
            answers));
    }

    // POST /api/v1/community/posts
    [HttpPost("posts")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("community-write")]
    [ProducesResponseType(typeof(PostDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<PostDto>> CreatePost(
        [FromBody] CreatePostRequest request,
        CancellationToken ct)
    {
        var studentId = StudentId;

        var title = request.Title?.Trim() ?? string.Empty;
        var content = request.Content?.Trim() ?? string.Empty;

        if (title.Length is < 5 or > 150)
        {
            throw new AppException("Title must be between 5 and 150 characters.", "VALIDATION_FAILED", 400);
        }

        if (content.Length is < 10 or > 4000)
        {
            throw new AppException("Content must be between 10 and 4000 characters.", "VALIDATION_FAILED", 400);
        }

        RejectUnsafeMarkup(title, "title");
        RejectUnsafeMarkup(content, "content");

        if (request.LessonId.HasValue)
        {
            var lessonExists = await _db.Lessons
                .WhereActive()
                .AnyAsync(l => l.Id == request.LessonId.Value, ct);
            if (!lessonExists)
            {
                throw new NotFoundException("Lesson", request.LessonId.Value);
            }
        }

        var post = new CommunityPost
        {
            UserId = studentId,
            LessonId = request.LessonId,
            Title = title,
            Content = content
        };

        _db.CommunityPosts.Add(post);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(
            nameof(GetPosts),
            new { lessonId = post.LessonId },
            new PostDto(post.Id, post.Title, post.Content, post.LessonId, post.UserId, post.CreatedAt));
    }

    // POST /api/v1/community/posts/{id}/answers
    [HttpPost("posts/{id:guid}/answers")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("community-write")]
    [ProducesResponseType(typeof(AnswerDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<AnswerDto>> CreateAnswer(
        Guid id,
        [FromBody] CreateAnswerRequest request,
        CancellationToken ct)
    {
        var studentId = StudentId;

        var content = request.Content?.Trim() ?? string.Empty;
        if (content.Length is < 1 or > 4000)
        {
            throw new AppException("Content must be between 1 and 4000 characters.", "VALIDATION_FAILED", 400);
        }

        RejectUnsafeMarkup(content, "content");

        var postExists = await _db.CommunityPosts.AnyAsync(p => p.Id == id, ct);
        if (!postExists)
        {
            throw new NotFoundException("Post", id);
        }

        var answer = new CommunityAnswer
        {
            PostId = id,
            UserId = studentId,
            Content = content
        };
        _db.CommunityAnswers.Add(answer);
        await _db.SaveChangesAsync(ct);

        var authorName = await _db.Users
            .Where(u => u.Id == studentId)
            .Select(u => u.FullName)
            .FirstAsync(ct);

        return StatusCode(
            StatusCodes.Status201Created,
            new AnswerDto(
                answer.Id,
                answer.PostId,
                answer.UserId,
                authorName,
                answer.Content,
                answer.IsBestAnswer,
                answer.CreatedAt));
    }

    // PATCH /api/v1/community/answers/{id}/best
    [HttpPatch("answers/{id:guid}/best")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("community-write")]
    public async Task<IActionResult> MarkBestAnswer(Guid id, CancellationToken ct)
    {
        var studentId = StudentId;

        var answerMeta = await _db.CommunityAnswers
            .AsNoTracking()
            .Where(a => a.Id == id)
            .Select(a => new { a.Id, a.PostId, PostAuthorId = a.Post.UserId })
            .FirstOrDefaultAsync(ct);

        if (answerMeta is null)
        {
            throw new NotFoundException("Answer", id);
        }

        if (answerMeta.PostAuthorId != studentId)
        {
            throw new ForbiddenException("Only the post author can mark a best answer.");
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.AcquireAdvisoryLockAsync($"community-best:{answerMeta.PostId}", ct);

        var answer = await _db.CommunityAnswers
            .FirstOrDefaultAsync(a => a.Id == id && a.PostId == answerMeta.PostId, ct);

        if (answer is null)
        {
            throw new NotFoundException("Answer", id);
        }

        if (answer.IsBestAnswer)
        {
            await tx.RollbackAsync(ct);
            return Ok();
        }

        var previousBest = await _db.CommunityAnswers
            .Where(a => a.PostId == answer.PostId && a.IsBestAnswer)
            .ToListAsync(ct);

        foreach (var sibling in previousBest)
        {
            sibling.IsBestAnswer = false;
        }

        answer.IsBestAnswer = true;
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Ok();
    }

    // DELETE /api/v1/community/answers/{id}
    [HttpDelete("answers/{id:guid}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteAnswer(Guid id, CancellationToken ct = default)
    {
        var adminId = _currentUser.UserId;
        if (adminId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid administrator identity.");
        }

        var answer = await _db.CommunityAnswers
            .FirstOrDefaultAsync(a => a.Id == id, ct);

        if (answer is null)
        {
            throw new NotFoundException("Answer", id);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        answer.IsDeleted = true;
        answer.DeletedAt = now;
        answer.DeletedBy = adminId;
        answer.IsBestAnswer = false;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "COMMUNITY_ANSWER_DELETED",
            Details = JsonSerializer.Serialize(new
            {
                answerId = answer.Id,
                postId = answer.PostId,
                correlationId = CorrelationContext.Current
            }, AuditJsonOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static readonly Regex UnsafeMarkupRegex = new(
        @"<\s*/?\s*(?:script|iframe|object|embed|svg|style)\b|on[a-z]{2,20}\s*=|javascript\s*:|data\s*:\s*text/html",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(100));

    private static void RejectUnsafeMarkup(string value, string field)
    {
        if (UnsafeMarkupRegex.IsMatch(value))
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    [field] = ["Disallowed HTML tags or script URIs are not permitted."]
                },
                ErrorCodes.ValidationError);
        }
    }
}
