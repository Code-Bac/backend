using System.Data;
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
    private readonly IUserSessionValidator _sessionValidator;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminController> _logger;

    public AdminController(
        CodeBacDbContext db,
        UserManager<AppUser> userManager,
        IAiService aiService,
        ICurrentUserService currentUser,
        IContentTypeRegistry registry,
        IUserSessionValidator sessionValidator,
        TimeProvider timeProvider,
        ILogger<AdminController> logger)
    {
        _db = db;
        _userManager = userManager;
        _aiService = aiService;
        _currentUser = currentUser;
        _registry = registry;
        _sessionValidator = sessionValidator;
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
            if (term.Length > 200)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["search"] = ["Search term cannot exceed 200 characters."]
                    },
                    ErrorCodes.ValidationError);
            }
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

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        post.IsDeleted = true;
        post.DeletedAt = now;
        post.UpdatedAt = now;

        await _db.CommunityAnswers
            .Where(a => a.PostId == id && !a.IsDeleted)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.IsDeleted, true)
                .SetProperty(a => a.DeletedAt, now)
                .SetProperty(a => a.DeletedBy, adminId), ct);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "COMMUNITY_POST_DELETED",
            Details = JsonSerializer.Serialize(new
            {
                postId = id,
                authorId = post.UserId,
                title = post.Title,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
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

    private static readonly string[] AllowedSummaryPdfFiles =
    [
        "ICT_AR__Sec1_Tr1.pdf",
        "Programming-ArtificialIntelligence-Ar-EB-part1_compressed.pdf",
        "Programming-ArtificialIntelligence-Ar-EB-part2_compressed.pdf"
    ];

    // POST /api/v1/admin/ai/generate-summary
    // Dispatches textbook PDF summarization to summary_AI via the AI gateway and stores
    // the resulting lesson summary (plus optional glossary concepts) as pending_review revisions.
    [HttpPost("ai/generate-summary")]
    [Authorize(Roles = "admin")]
    [EnableRateLimiting("ai")]
    public async Task<ActionResult<GeneratedSummaryResponse>> GenerateSummary(
        [FromBody] GenerateSummaryRequest request, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request.StartPage < 1)
        {
            errors["startPage"] = ["startPage must be at least 1."];
        }
        if (request.EndPage < request.StartPage)
        {
            errors["endPage"] = ["endPage must be greater than or equal to startPage."];
        }
        else if (request.EndPage - request.StartPage > 100)
        {
            errors["endPage"] = ["Page range must not exceed 100 pages."];
        }

        string? cleanPdfFile = null;
        if (!string.IsNullOrWhiteSpace(request.PdfFile))
        {
            var trimmed = request.PdfFile.Trim();
            if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..", StringComparison.Ordinal) ||
                trimmed.Contains(':') || trimmed.Contains('\0'))
            {
                errors["pdfFile"] = ["pdfFile must be a plain filename without path separators, drive letters, null bytes, or traversal."];
            }
            else if (!AllowedSummaryPdfFiles.Contains(trimmed, StringComparer.Ordinal))
            {
                errors["pdfFile"] =
                [
                    $"pdfFile must be one of the allowed textbook PDFs: {string.Join(", ", AllowedSummaryPdfFiles)}."
                ];
            }
            else
            {
                cleanPdfFile = trimmed;
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                errors,
                ErrorCodes.ValidationError);
        }

        var lesson = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .Where(l => l.Id == request.LessonId)
            .Select(l => new
            {
                l.Id,
                l.TitleAr,
                UnitTitleAr = l.Unit.TitleAr,
                SubjectTitleAr = l.Unit.Subject.TitleAr
            })
            .FirstOrDefaultAsync(ct);

        if (lesson is null)
        {
            throw new NotFoundException("Lesson", request.LessonId);
        }

        var summaryResult = await _aiService.SummarizeLessonAsync(
            new SummarizeLessonRequestDto(
                Unit: lesson.UnitTitleAr,
                LessonTitle: lesson.TitleAr,
                StartPage: request.StartPage,
                EndPage: request.EndPage,
                Subject: lesson.SubjectTitleAr,
                PdfFile: cleanPdfFile),
            ct);

        var adminId = _currentUser.UserId;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var summaryDescriptor = _registry.Resolve("summary");
        var markdownContent = FormatSummaryMarkdown(summaryResult);
        var summarySnapshot = JsonSerializer.Serialize(new
        {
            lessonId = request.LessonId,
            scope = "Lesson",
            content = markdownContent
        }, SnapshotOptions);

        summaryDescriptor.ValidateSnapshot(summarySnapshot, isCreate: true);

        var summaryRevision = new ContentRevision
        {
            EntityType = summaryDescriptor.CanonicalType,
            EntityId = null,
            RevisionNumber = 1,
            ContentSnapshot = summarySnapshot,
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = now
        };

        var revisionsToAdd = new List<ContentRevision> { summaryRevision };
        var glossaryRevisionIds = new List<Guid>();

        if (request.IncludeGlossary && summaryResult.KeyConcepts.Count > 0)
        {
            var glossaryDescriptor = _registry.Resolve("glossary");
            foreach (var concept in summaryResult.KeyConcepts)
            {
                var glossarySnapshot = JsonSerializer.Serialize(new
                {
                    termAr = concept.Term,
                    termEn = concept.Term,
                    definitionAr = concept.Definition,
                    definitionEn = concept.Definition,
                    lessonIds = new[] { request.LessonId }
                }, SnapshotOptions);

                glossaryDescriptor.ValidateSnapshot(glossarySnapshot, isCreate: true);

                var glossaryRevision = new ContentRevision
                {
                    EntityType = glossaryDescriptor.CanonicalType,
                    EntityId = null,
                    RevisionNumber = 1,
                    ContentSnapshot = glossarySnapshot,
                    AuthorId = adminId,
                    Status = RevisionStatus.PendingReview,
                    CreatedAt = now
                };
                revisionsToAdd.Add(glossaryRevision);
                glossaryRevisionIds.Add(glossaryRevision.Id);
            }
        }

        _db.ContentRevisions.AddRange(revisionsToAdd);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "AI_SUMMARY_GENERATED",
            Details = JsonSerializer.Serialize(new
            {
                lessonId = request.LessonId,
                startPage = request.StartPage,
                endPage = request.EndPage,
                summaryRevisionId = summaryRevision.Id,
                glossaryRevisionIds,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Admin action {Action}: AI generated summary revision {SummaryRevisionId} and {GlossaryCount} glossary revision(s) for lesson {LessonId} by admin {AdminId}.",
            "AI_SUMMARY_GENERATED", summaryRevision.Id, glossaryRevisionIds.Count, request.LessonId, adminId);

        return Ok(new GeneratedSummaryResponse(
            request.LessonId,
            summaryRevision.Id,
            glossaryRevisionIds));
    }

    private static string FormatSummaryMarkdown(SummarizeLessonResponseDto result)
    {
        var baseSummary = result.Summary.Trim();
        if (result.MainPoints.Count == 0)
        {
            return baseSummary;
        }

        var bullets = string.Join('\n', result.MainPoints.Select(p => $"- {p}"));
        return $"{baseSummary}\n\n### النقاط الرئيسية\n{bullets}";
    }
}
