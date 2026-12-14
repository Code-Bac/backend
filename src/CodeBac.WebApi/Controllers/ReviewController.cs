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
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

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

        await ApplySnapshotAsync(revision.EntityType, revision.EntityId, revision.ContentSnapshot, ct);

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
    /// Applies the revision snapshot to the live table. Only whitelisted mutable fields per
    /// entity type are copied; unknown snapshot fields are ignored. Snapshot fields use
    /// camelCase JSON produced by the authoring pipeline.
    /// </summary>
    private async Task ApplySnapshotAsync(string entityType, Guid entityId, string snapshot, CancellationToken ct)
    {
        Dictionary<string, JsonElement> fields;
        try
        {
            fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(snapshot, SnapshotOptions)
                     ?? throw new ConflictException("Revision snapshot is empty.", "INVALID_SNAPSHOT");
        }
        catch (JsonException ex)
        {
            throw new ConflictException($"Revision snapshot is not valid JSON: {ex.Message}", "INVALID_SNAPSHOT");
        }

        switch (entityType.Trim().ToLowerInvariant())
        {
            case "lesson":
            {
                var lesson = await _db.Lessons.WhereActive().FirstOrDefaultAsync(l => l.Id == entityId, ct)
                             ?? throw new NotFoundException("Lesson", entityId);
                if (fields.TryGetValue("titleAr", out var v)) lesson.TitleAr = v.GetString() ?? lesson.TitleAr;
                if (fields.TryGetValue("titleEn", out var v2)) lesson.TitleEn = v2.GetString() ?? lesson.TitleEn;
                if (fields.TryGetValue("content", out var v3)) lesson.Content = v3.GetString() ?? lesson.Content;
                lesson.UpdatedAt = DateTime.UtcNow;
                break;
            }
            case "exercise":
            {
                var exercise = await _db.Exercises.WhereActive().FirstOrDefaultAsync(e => e.Id == entityId, ct)
                               ?? throw new NotFoundException("Exercise", entityId);
                if (fields.TryGetValue("title", out var v)) exercise.Title = v.GetString() ?? exercise.Title;
                if (fields.TryGetValue("description", out var v2)) exercise.Description = v2.GetString() ?? exercise.Description;
                if (fields.TryGetValue("starterCode", out var v3)) exercise.StarterCode = v3.GetString() ?? exercise.StarterCode;
                if (fields.TryGetValue("solutionCode", out var v4)) exercise.SolutionCode = v4.GetString() ?? exercise.SolutionCode;
                break;
            }
            case "question":
            {
                var question = await _db.Questions.WhereActive().FirstOrDefaultAsync(q => q.Id == entityId, ct)
                               ?? throw new NotFoundException("Question", entityId);
                if (fields.TryGetValue("questionText", out var v)) question.QuestionText = v.GetString() ?? question.QuestionText;
                if (fields.TryGetValue("explanation", out var v2)) question.Explanation = v2.GetString();
                break;
            }
            default:
                throw new ConflictException(
                    $"Unsupported entity type '{entityType}'. Supported: lesson, exercise, question.",
                    "UNSUPPORTED_ENTITY_TYPE");
        }
    }
}
