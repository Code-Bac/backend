using System.Data;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

/// <summary>
/// Content governance pipeline (Task BE-18): reviewers inspect pending revisions, and an
/// approval atomically applies the JSON snapshot to the live table, records the review,
/// and writes an audit log entry.
/// </summary>
[ApiController]
[Route("api/v1/review")]
[Authorize(Roles = "reviewer")]
public class ReviewController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly ILogger<ReviewController> _logger;

    public ReviewController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        ILogger<ReviewController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _logger = logger;
    }

    // GET /api/v1/review/revisions
    [HttpGet("revisions")]
    public async Task<ActionResult<List<RevisionSummaryDto>>> GetRevisions(CancellationToken ct)
    {
        var revisions = await _db.ContentRevisions
            .AsNoTracking()
            .Where(r => r.Status == RevisionStatus.PendingReview)
            .OrderBy(r => r.CreatedAt)
            .Select(r => new RevisionSummaryDto(
                r.Id,
                r.EntityType,
                r.EntityId,
                r.Status.ToString(),
                r.AuthorId,
                r.CreatedAt,
                r.RevisionNumber))
            .ToListAsync(ct);

        return Ok(revisions);
    }

    // GET /api/v1/review/revisions/{id}
    [HttpGet("revisions/{id:guid}")]
    public async Task<ActionResult<RevisionDetailDto>> GetRevision(Guid id, CancellationToken ct)
    {
        var revision = await _db.ContentRevisions
            .AsNoTracking()
            .Include(r => r.Reviews)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision == null)
        {
            throw new NotFoundException("Revision", id);
        }

        return Ok(new RevisionDetailDto(
            revision.Id,
            revision.EntityType,
            revision.EntityId,
            revision.Status.ToString(),
            revision.AuthorId,
            revision.ContentSnapshot,
            revision.CreatedAt,
            revision.Reviews
                .OrderBy(rv => rv.ReviewedAt)
                .Select(rv => new RevisionReviewDto(rv.ReviewerId, rv.Decision, rv.Comments, rv.ReviewedAt))
                .ToList(),
            revision.RevisionNumber));
    }

    // POST /api/v1/review/revisions/{id}/approve
    [HttpPost("revisions/{id:guid}/approve")]
    public async Task<IActionResult> ApproveRevision(Guid id, [FromBody] ApproveRevisionRequest? request, CancellationToken ct)
    {
        var reviewerId = RequireReviewer();
        var now = DateTime.UtcNow;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('rev-approve:' || {id}));", ct);

        var revision = await _db.ContentRevisions
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision == null)
        {
            throw new NotFoundException("Revision", id);
        }

        if (revision.Status != RevisionStatus.PendingReview)
        {
            throw new ConflictException(
                $"Only pending revisions can be approved (current status: {revision.Status}).",
                "REVISION_NOT_PENDING");
        }

        ContentRevisionHelper.EnsureValidEntityId(revision.EntityId);
        var normalizedType = ContentRevisionHelper.NormalizeEntityType(revision.EntityType);

        if (revision.EntityId is null)
        {
            var createdEntityId = await CreateEntityFromSnapshotAsync(normalizedType, revision.ContentSnapshot, now, ct);
            revision.EntityId = createdEntityId;
            revision.RevisionNumber = await ContentRevisionHelper.AllocateNextRevisionNumberAsync(
                _db, normalizedType, createdEntityId, ct);
        }
        else
        {
            await ContentRevisionHelper.AcquireContentLockAsync(_db, normalizedType, revision.EntityId.Value, ct);
            await ApplySnapshotAsync(normalizedType, revision.EntityId.Value, revision.ContentSnapshot, ct);
        }

        revision.Status = RevisionStatus.Approved;

        _db.ContentReviews.Add(new ContentReview
        {
            RevisionId = revision.Id,
            ReviewerId = reviewerId,
            Decision = ReviewDecision.Approved,
            Comments = request?.Comments,
            ReviewedAt = now
        });

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = reviewerId,
            Action = "REVISION_APPROVED",
            Details = $"revision={revision.Id}; entity={revision.EntityType}:{revision.EntityId}",
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        _logger.LogInformation(
            "Revision {RevisionId} ({EntityType}:{EntityId}) approved by {ReviewerId}.",
            revision.Id, revision.EntityType, revision.EntityId, reviewerId);

        return NoContent();
    }

    // POST /api/v1/review/revisions/{id}/reject
    [HttpPost("revisions/{id:guid}/reject")]
    public async Task<IActionResult> RejectRevision(Guid id, [FromBody] RejectRevisionRequest request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Comments))
        {
            throw new AppException("Rejection comments are required.", "COMMENTS_REQUIRED", 400);
        }

        var reviewerId = RequireReviewer();
        var now = DateTime.UtcNow;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('rev-approve:' || {id}));", ct);

        var revision = await _db.ContentRevisions
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision == null)
        {
            throw new NotFoundException("Revision", id);
        }

        if (revision.Status != RevisionStatus.PendingReview)
        {
            throw new ConflictException(
                $"Only pending revisions can be rejected (current status: {revision.Status}).",
                "REVISION_NOT_PENDING");
        }

        revision.Status = RevisionStatus.Rejected;

        _db.ContentReviews.Add(new ContentReview
        {
            RevisionId = revision.Id,
            ReviewerId = reviewerId,
            Decision = ReviewDecision.Rejected,
            Comments = request.Comments.Trim(),
            ReviewedAt = now
        });

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = reviewerId,
            Action = "REVISION_REJECTED",
            Details = $"revision={revision.Id}; entity={revision.EntityType}:{revision.EntityId}",
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return NoContent();
    }

    private Guid RequireReviewer()
    {
        var reviewerId = _currentUser.UserId;
        if (reviewerId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid reviewer identity.");
        }
        return reviewerId;
    }

    /// <summary>
    /// Creates a new live entity from a <c>content_id = NULL</c> revision snapshot and returns
    /// its newly generated primary key.
    /// </summary>
    private async Task<Guid> CreateEntityFromSnapshotAsync(
        string entityType,
        string snapshot,
        DateTime now,
        CancellationToken ct)
    {
        var fields = ContentRevisionHelper.ValidateAndParseSnapshot(entityType, snapshot, isNewContent: true);

        switch (entityType)
        {
            case "lesson":
            {
                var unitId = ContentRevisionHelper.RequireGuid(fields, "unitId");
                var unitExists = await _db.Units.WhereActive().AnyAsync(u => u.Id == unitId, ct);
                if (!unitExists)
                {
                    throw new NotFoundException("Unit", unitId);
                }

                var nextOrder = ContentRevisionHelper.GetOptionalInt(fields, "orderIndex")
                    ?? ((await _db.Lessons.Where(l => l.UnitId == unitId).MaxAsync(l => (int?)l.OrderIndex, ct)) ?? 0) + 1;

                var lesson = new Lesson
                {
                    Id = Guid.NewGuid(),
                    UnitId = unitId,
                    TitleAr = ContentRevisionHelper.RequireNonEmptyString(fields, "titleAr"),
                    TitleEn = ContentRevisionHelper.RequireNonEmptyString(fields, "titleEn"),
                    Content = ContentRevisionHelper.GetOptionalString(fields, "content"),
                    TextbookReference = ContentRevisionHelper.GetOptionalString(fields, "textbookReference"),
                    EstimatedDuration = ContentRevisionHelper.GetOptionalInt(fields, "estimatedDuration"),
                    OrderIndex = nextOrder,
                    UpdatedAt = now,
                    CreatedAt = now
                };
                _db.Lessons.Add(lesson);
                return lesson.Id;
            }
            case "exercise":
            {
                var lessonId = ContentRevisionHelper.RequireGuid(fields, "lessonId");
                var lessonExists = await _db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
                if (!lessonExists)
                {
                    throw new NotFoundException("Lesson", lessonId);
                }

                var nextOrder = ContentRevisionHelper.GetOptionalInt(fields, "orderIndex")
                    ?? ((await _db.Exercises.Where(e => e.LessonId == lessonId).MaxAsync(e => (int?)e.OrderIndex, ct)) ?? 0) + 1;

                var exercise = new Exercise
                {
                    Id = Guid.NewGuid(),
                    LessonId = lessonId,
                    Title = ContentRevisionHelper.RequireNonEmptyString(fields, "title"),
                    Description = ContentRevisionHelper.RequireNonEmptyString(fields, "description"),
                    StarterCode = ContentRevisionHelper.GetOptionalString(fields, "starterCode") ?? string.Empty,
                    SolutionCode = ContentRevisionHelper.GetOptionalString(fields, "solutionCode") ?? string.Empty,
                    Difficulty = ContentRevisionHelper.GetOptionalString(fields, "difficulty"),
                    OrderIndex = nextOrder,
                    CreatedAt = now
                };
                _db.Exercises.Add(exercise);
                return exercise.Id;
            }
            case "question":
            {
                var lessonId = ContentRevisionHelper.RequireGuid(fields, "lessonId");
                var lessonExists = await _db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
                if (!lessonExists)
                {
                    throw new NotFoundException("Lesson", lessonId);
                }

                var question = new Question
                {
                    Id = Guid.NewGuid(),
                    LessonId = lessonId,
                    QuestionText = ContentRevisionHelper.RequireNonEmptyString(fields, "questionText"),
                    QuestionType = ContentRevisionHelper.GetOptionalString(fields, "questionType") ?? "MultipleChoice",
                    Difficulty = ContentRevisionHelper.GetOptionalString(fields, "difficulty") ?? "Medium",
                    Explanation = ContentRevisionHelper.GetOptionalString(fields, "explanation"),
                    TextbookReference = ContentRevisionHelper.GetOptionalString(fields, "textbookReference"),
                    CreatedAt = now
                };
                _db.Questions.Add(question);

                var optionsEl = fields["options"];
                if (optionsEl[0].ValueKind == JsonValueKind.String)
                {
                    var correctIndex = fields["correctIndex"].GetInt32();
                    for (var i = 0; i < optionsEl.GetArrayLength(); i++)
                    {
                        _db.AnswerOptions.Add(new AnswerOption
                        {
                            Id = Guid.NewGuid(),
                            QuestionId = question.Id,
                            OptionText = optionsEl[i].GetString()!.Trim(),
                            IsCorrect = i == correctIndex,
                            CreatedAt = now
                        });
                    }
                }
                else
                {
                    foreach (var item in optionsEl.EnumerateArray())
                    {
                        var isCorrect = item.TryGetProperty("isCorrect", out var corr) && corr.ValueKind == JsonValueKind.True;
                        _db.AnswerOptions.Add(new AnswerOption
                        {
                            Id = Guid.NewGuid(),
                            QuestionId = question.Id,
                            OptionText = item.GetProperty("optionText").GetString()!.Trim(),
                            IsCorrect = isCorrect,
                            CreatedAt = now
                        });
                    }
                }

                return question.Id;
            }
            default:
                throw new ConflictException(
                    $"Unsupported entity type '{entityType}'. Supported: lesson, exercise, question.",
                    ErrorCodes.UnsupportedEntityType);
        }
    }

    /// <summary>
    /// Applies the revision snapshot to the live table. Only whitelisted mutable fields per
    /// entity type are copied; unknown snapshot fields are ignored. Snapshot fields use
    /// camelCase JSON produced by the authoring pipeline.
    /// </summary>
    private async Task ApplySnapshotAsync(string entityType, Guid entityId, string snapshot, CancellationToken ct)
    {
        var fields = ContentRevisionHelper.ValidateAndParseSnapshot(entityType, snapshot, isNewContent: false);

        switch (entityType)
        {
            case "lesson":
            {
                var lesson = await _db.Lessons.WhereActive().FirstOrDefaultAsync(l => l.Id == entityId, ct)
                             ?? throw new NotFoundException("Lesson", entityId);
                if (fields.ContainsKey("titleAr")) lesson.TitleAr = ContentRevisionHelper.GetOptionalString(fields, "titleAr") ?? lesson.TitleAr;
                if (fields.ContainsKey("titleEn")) lesson.TitleEn = ContentRevisionHelper.GetOptionalString(fields, "titleEn") ?? lesson.TitleEn;
                if (fields.ContainsKey("content")) lesson.Content = ContentRevisionHelper.GetOptionalString(fields, "content") ?? lesson.Content;
                lesson.UpdatedAt = DateTime.UtcNow;
                break;
            }
            case "exercise":
            {
                var exercise = await _db.Exercises.WhereActive().FirstOrDefaultAsync(e => e.Id == entityId, ct)
                               ?? throw new NotFoundException("Exercise", entityId);
                if (fields.ContainsKey("title")) exercise.Title = ContentRevisionHelper.GetOptionalString(fields, "title") ?? exercise.Title;
                if (fields.ContainsKey("description")) exercise.Description = ContentRevisionHelper.GetOptionalString(fields, "description") ?? exercise.Description;
                if (fields.ContainsKey("starterCode")) exercise.StarterCode = ContentRevisionHelper.GetOptionalString(fields, "starterCode") ?? exercise.StarterCode;
                if (fields.ContainsKey("solutionCode")) exercise.SolutionCode = ContentRevisionHelper.GetOptionalString(fields, "solutionCode") ?? exercise.SolutionCode;
                break;
            }
            case "question":
            {
                var question = await _db.Questions.WhereActive().FirstOrDefaultAsync(q => q.Id == entityId, ct)
                               ?? throw new NotFoundException("Question", entityId);
                if (fields.ContainsKey("questionText")) question.QuestionText = ContentRevisionHelper.GetOptionalString(fields, "questionText") ?? question.QuestionText;
                if (fields.ContainsKey("explanation")) question.Explanation = ContentRevisionHelper.GetOptionalString(fields, "explanation");
                break;
            }
            default:
                throw new ConflictException(
                    $"Unsupported entity type '{entityType}'. Supported: lesson, exercise, question.",
                    ErrorCodes.UnsupportedEntityType);
        }
    }
}
