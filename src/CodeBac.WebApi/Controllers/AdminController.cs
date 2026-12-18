using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

/// <summary>Row of the admin user list.</summary>
public record AdminUserDto(
    Guid UserId,
    string FullName,
    string Email,
    string Role,
    bool EmailVerified,
    bool IsActive,
    int TotalPoints,
    DateTime CreatedAt);

/// <summary>Body of <c>PATCH /api/v1/admin/users/{id}/status</c>.</summary>
public record UpdateUserStatusRequest(bool IsActive);

[ApiController]
[Route("api/v1/admin")]
[Authorize]
public partial class AdminController : ControllerBase
{
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    private readonly CodeBacDbContext _db;
    private readonly IAiService _aiService;
    private readonly ICurrentUserService _currentUser;
    private readonly IContentTypeRegistry _registry;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminController> _logger;

    public AdminController(
        CodeBacDbContext db,
        IAiService aiService,
        ICurrentUserService currentUser,
        IContentTypeRegistry registry,
        TimeProvider timeProvider,
        ILogger<AdminController> logger)
    {
        _db = db;
        _aiService = aiService;
        _currentUser = currentUser;
        _registry = registry;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    // GET /api/v1/admin/users?page=1&pageSize=20&search=...
    [HttpGet("users")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<PagedResult<AdminUserDto>>> GetUsers(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.Users
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(u => u.FullName.Contains(term) || u.Email.Contains(term));
        }

        var result = await query
            .OrderBy(u => u.CreatedAt)
            .ThenBy(u => u.Id)
            .Select(u => new AdminUserDto(
                u.Id,
                u.FullName,
                u.Email,
                u.Role.ToString().ToLowerInvariant(),
                u.EmailVerified,
                u.IsActive,
                u.StudentProfile != null ? u.StudentProfile.TotalPoints : 0,
                u.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(result);
    }

    // PATCH /api/v1/admin/users/{id}/status
    [HttpPatch("users/{id:guid}/status")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> UpdateUserStatus(Guid id, [FromBody] UpdateUserStatusRequest request, CancellationToken ct)
    {
        var adminId = _currentUser.UserId;

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null)
        {
            throw new NotFoundException("User", id);
        }

        if (user.Id == adminId && !request.IsActive)
        {
            throw new AppException("Administrators cannot suspend themselves.", "SELF_SUSPENSION", 400);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        user.IsActive = request.IsActive;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = request.IsActive ? "USER_ACTIVATED" : "USER_SUSPENDED",
            Details = JsonSerializer.Serialize(new
            {
                targetUserId = id,
                isActive = request.IsActive,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("User {TargetUser} {State} by admin {AdminId}.",
            id, request.IsActive ? "activated" : "suspended", adminId);

        return NoContent();
    }

    // DELETE /api/v1/admin/community/posts/{id}
    [HttpDelete("community/posts/{id:guid}")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> DeleteCommunityPost(Guid id, CancellationToken ct)
    {
        var adminId = _currentUser.UserId;

        var post = await _db.CommunityPosts.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (post == null)
        {
            throw new NotFoundException("Community post", id);
        }

        // Answers cascade via the FK's DeleteBehavior.Cascade.
        _db.CommunityPosts.Remove(post);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "COMMUNITY_POST_DELETED",
            Details = JsonSerializer.Serialize(new
            {
                postId = id,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        });

        await _db.SaveChangesAsync(ct);

        return NoContent();
    }

    // POST /api/v1/admin/ai/generate-questions
    // Dispatches question generation to the FastAPI service and stores every generated
    // question as a CONTENT_REVISIONS row with status = pending_review for the reviewers.
    [HttpPost("ai/generate-questions")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<GeneratedQuestionsResponse>> GenerateQuestions(
        [FromBody] GenerateQuestionsRequest request, CancellationToken ct)
    {
        if (request.Count is < 1 or > 20)
        {
            throw new AppException("Count must be between 1 and 20.", "INVALID_COUNT", 400);
        }

        var lesson = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(l => l.Id == request.LessonId, ct);

        if (lesson == null)
        {
            throw new NotFoundException("Lesson", request.LessonId);
        }

        var generated = await _aiService.GenerateQuestionsAsync(
            new GenerateQuestionsRequestDto(request.LessonId, request.Count, request.Difficulty),
            ct);

        var adminId = _currentUser.UserId;
        var revisionIds = new List<Guid>();

        foreach (var question in generated)
        {
            if (question.Options is not { Count: >= 2 } ||
                question.CorrectIndex < 0 || question.CorrectIndex >= question.Options.Count)
            {
                _logger.LogWarning(
                    "Skipping AI question with invalid options for lesson {LessonId}.", request.LessonId);
                continue;
            }

            var snapshot = JsonSerializer.Serialize(new
            {
                lessonId = request.LessonId,
                questionText = question.QuestionText,
                questionType = "MultipleChoice",
                difficulty = question.Difficulty,
                explanation = question.Explanation,
                options = question.Options,
                correctIndex = question.CorrectIndex
            }, SnapshotOptions);

            ContentRevisionHelper.ValidateAndParseSnapshot("question", snapshot, isNewContent: true);

            var revision = new ContentRevision
            {
                EntityType = "question",
                EntityId = null, // new question: no live entity until a reviewer approves creation
                ContentSnapshot = snapshot,
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = DateTime.UtcNow
            };
            _db.ContentRevisions.Add(revision);
            revisionIds.Add(revision.Id);
        }

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "AI_QUESTIONS_GENERATED",
            Details = JsonSerializer.Serialize(new
            {
                lessonId = request.LessonId,
                requested = request.Count,
                created = revisionIds.Count,
                revisionIds,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        });

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "AI generated {Created} question revision(s) for lesson {LessonId} (requested {Requested}).",
            revisionIds.Count, request.LessonId, request.Count);

        return Ok(new GeneratedQuestionsResponse(
            request.LessonId,
            request.Count,
            revisionIds.Count,
            revisionIds));
    }
}
