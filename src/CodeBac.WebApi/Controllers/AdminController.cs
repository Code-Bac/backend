using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Admin;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/admin")]
[Authorize]
public partial class AdminController : ControllerBase
{
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    private readonly CodeBacDbContext _db;
    private readonly UserManager<AppUser> _userManager;
    private readonly IAiService _aiService;
    private readonly ICurrentUserService _currentUser;
    private readonly IContentTypeRegistry _registry;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminController> _logger;

    public AdminController(
        CodeBacDbContext db,
        UserManager<AppUser> userManager,
        IAiService aiService,
        ICurrentUserService currentUser,
        IContentTypeRegistry registry,
        TimeProvider timeProvider,
        ILogger<AdminController> logger)
    {
        _db = db;
        _userManager = userManager;
        _aiService = aiService;
        _currentUser = currentUser;
        _registry = registry;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    // GET /api/v1/admin/users?page=1&pageSize=20&search=...&role=...
    [HttpGet("users")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<PagedResult<AdminUserDto>>> GetUsers(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        [FromQuery] string? search = null,
        [FromQuery] string? role = null,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        UserRole? roleFilter = null;
        if (!string.IsNullOrWhiteSpace(role))
        {
            roleFilter = role.Trim().ToLowerInvariant() switch
            {
                "student" => UserRole.Student,
                "parent" => UserRole.Parent,
                "admin" => UserRole.Admin,
                "reviewer" => UserRole.Reviewer,
                _ => throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["role"] = ["Role filter must be one of: student, parent, admin, reviewer."]
                    },
                    ErrorCodes.ValidationError)
            };
        }

        var query = _db.Users
            .AsNoTracking()
            .AsQueryable();

        if (roleFilter.HasValue)
        {
            query = query.Where(u => u.Role == roleFilter.Value);
        }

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
                u.CreatedAt,
                u.IsActive ? "active" : "suspended"))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(result);
    }

    // PATCH /api/v1/admin/users/{id}/status (legacy alias)
    [HttpPatch("users/{id:guid}/status")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> UpdateUserStatus(Guid id, [FromBody] UpdateUserStatusRequest request, CancellationToken ct) =>
        SetUserActiveStateAsync(
            id,
            request.IsActive,
            request.IsActive ? "USER_ACTIVATED" : "USER_SUSPENDED",
            ErrorCodes.SelfSuspension,
            ct);

    // DELETE /api/v1/admin/community/posts/{id}
    [HttpDelete("community/posts/{id:guid}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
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
        _logger.LogInformation(
            "Admin action {Action}: post {PostId} deleted by admin {AdminId}.",
            "COMMUNITY_POST_DELETED", id, adminId);

        return NoContent();
    }

    // POST /api/v1/admin/ai/generate-questions
    // Dispatches question generation to the FastAPI service and stores every generated
    // question as a CONTENT_REVISIONS row with status = pending_review for the reviewers.
    [HttpPost("ai/generate-questions")]
    [Authorize(Roles = "admin")]
    [EnableRateLimiting("ai")]
    public async Task<ActionResult<GeneratedQuestionsResponse>> GenerateQuestions(
        [FromBody] GenerateQuestionsRequest request, CancellationToken ct)
    {
        int effectiveRequestedCount;
        if (request.McqCount.HasValue || request.TrueFalseCount.HasValue)
        {
            var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (request.McqCount is < 0)
            {
                errors["mcqCount"] = ["mcqCount cannot be negative."];
            }
            if (request.TrueFalseCount is < 0)
            {
                errors["trueFalseCount"] = ["trueFalseCount cannot be negative."];
            }
            if (errors.Count > 0)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    errors,
                    ErrorCodes.ValidationError);
            }

            effectiveRequestedCount = (request.McqCount ?? 0) + (request.TrueFalseCount ?? 0);
            if (effectiveRequestedCount is < 1 or > 20)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["count"] = ["Total requested questions (mcqCount + trueFalseCount) must be between 1 and 20."]
                    },
                    ErrorCodes.ValidationError);
            }
        }
        else
        {
            if (request.Count is < 1 or > 20)
            {
                throw new AppException("Count must be between 1 and 20.", "INVALID_COUNT", 400);
            }
            effectiveRequestedCount = request.Count;
        }

        var lesson = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(l => l.Id == request.LessonId, ct);

        if (lesson == null)
        {
            throw new NotFoundException("Lesson", request.LessonId);
        }

        var lessonContext = lesson.Content?.Trim();
        if (string.IsNullOrEmpty(lessonContext) || lessonContext.Length < 50)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["lessonId"] = ["Lesson content must contain at least 50 characters before generating AI questions."]
                },
                ErrorCodes.ValidationError);
        }

        var generated = await _aiService.GenerateQuestionsAsync(
            new GenerateQuestionsRequestDto(
                request.LessonId,
                effectiveRequestedCount,
                request.Difficulty,
                Context: lessonContext,
                McqCount: request.McqCount,
                TrueFalseCount: request.TrueFalseCount),
            ct);

        var descriptor = _registry.Resolve("question");
        var adminId = _currentUser.UserId;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var revisionsToAdd = new List<ContentRevision>(generated.Count);

        foreach (var question in generated)
        {
            var questionType = QuestionTypes.Normalize(question.QuestionType);

            var snapshot = JsonSerializer.Serialize(new
            {
                lessonId = request.LessonId,
                questionText = question.QuestionText,
                questionType,
                difficulty = string.IsNullOrWhiteSpace(question.Difficulty) ? "Medium" : question.Difficulty.Trim(),
                explanation = question.Explanation,
                options = question.Options,
                correctIndex = question.CorrectIndex
            }, SnapshotOptions);

            descriptor.ValidateSnapshot(snapshot, isCreate: true);

            revisionsToAdd.Add(new ContentRevision
            {
                EntityType = descriptor.CanonicalType,
                EntityId = null, // new question: no live entity until a reviewer approves creation
                RevisionNumber = 1,
                ContentSnapshot = snapshot,
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = now
            });
        }

        var revisionIds = revisionsToAdd.Select(r => r.Id).ToList();
        _db.ContentRevisions.AddRange(revisionsToAdd);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "AI_QUESTIONS_GENERATED",
            Details = JsonSerializer.Serialize(new
            {
                lessonId = request.LessonId,
                requested = effectiveRequestedCount,
                created = revisionIds.Count,
                revisionIds,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Admin action {Action}: AI generated {Created} question revision(s) for lesson {LessonId} (requested {Requested}) by admin {AdminId}.",
            "AI_QUESTIONS_GENERATED", revisionIds.Count, request.LessonId, effectiveRequestedCount, adminId);

        return Ok(new GeneratedQuestionsResponse(
            request.LessonId,
            effectiveRequestedCount,
            revisionIds.Count,
            revisionIds));
    }
}
