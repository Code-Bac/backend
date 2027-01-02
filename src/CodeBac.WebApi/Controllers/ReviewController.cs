using System.Data;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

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
    private static readonly JsonSerializerOptions AuditJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly IContentTypeRegistry _registry;
    private readonly TimeProvider _timeProvider;
    private readonly bool _reindexQueueEnabled;
    private readonly ILogger<ReviewController> _logger;

    public ReviewController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        IContentTypeRegistry registry,
        TimeProvider timeProvider,
        IConfiguration configuration,
        ILogger<ReviewController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _registry = registry;
        _timeProvider = timeProvider;
        _reindexQueueEnabled = configuration.GetValue<bool>("Content:ReindexQueueEnabled");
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
            .Take(200)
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

        string? publishedSnapshot = null;
        if (revision.EntityId.HasValue && _registry.TryResolve(revision.EntityType, out var descriptor) && descriptor is not null)
        {
            publishedSnapshot = await descriptor.GetPublishedSnapshotJsonAsync(_db, revision.EntityId.Value, ct);
        }

        var diff = RevisionDiffBuilder.BuildDiff(publishedSnapshot, revision.ContentSnapshot);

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
            revision.RevisionNumber,
            diff));
    }

    // POST /api/v1/review/revisions/{id}/approve
    [HttpPost("revisions/{id:guid}/approve")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ApproveRevision(Guid id, [FromBody] ApproveRevisionRequest? request, CancellationToken ct)
    {
        if (request?.Comments is { Length: > 2000 })
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["comments"] = ["Review comments cannot exceed 2000 characters."]
                });
        }

        var reviewerId = RequireReviewer();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.AcquireAdvisoryLockAsync($"rev-approve:{id}", ct);

        var revision = await _db.ContentRevisions
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision == null)
        {
            throw new NotFoundException("Revision", id);
        }

        if (revision.AuthorId == reviewerId)
        {
            throw new ForbiddenException("Reviewers cannot approve revisions they authored.");
        }

        if (revision.Status != RevisionStatus.PendingReview)
        {
            throw new ConflictException(
                $"Only pending revisions can be approved (current status: {revision.Status}).",
                ErrorCodes.RevisionNotPending);
        }

        ContentRevisionHelper.EnsureValidEntityId(revision.EntityId);
        var descriptor = _registry.Resolve(revision.EntityType);
        var canonicalType = descriptor.CanonicalType;

        if (revision.EntityId is null)
        {
            var createdEntityId = await descriptor.CreateFromSnapshotAsync(_db, revision.ContentSnapshot, now, ct);
            revision.EntityId = createdEntityId;
            revision.RevisionNumber = await ContentRevisionHelper.AllocateNextRevisionNumberAsync(
                _db, canonicalType, createdEntityId, ct, excludeRevisionId: revision.Id);
        }
        else
        {
            await ContentRevisionHelper.AcquireContentLockAsync(_db, canonicalType, revision.EntityId.Value, ct);
            await descriptor.UpdateFromSnapshotAsync(_db, revision.EntityId.Value, revision.ContentSnapshot, now, ct);
        }

        revision.EntityType = canonicalType;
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
            Details = JsonSerializer.Serialize(new
            {
                revisionId = revision.Id,
                entityType = canonicalType,
                entityId = revision.EntityId,
                revisionNumber = revision.RevisionNumber,
                correlationId = CorrelationContext.Current
            }, AuditJsonOptions),
            CreatedAt = now
        });

        if (_reindexQueueEnabled)
        {
            _db.ContentReindexQueue.Add(new ContentReindexQueue
            {
                EntityType = canonicalType,
                EntityId = revision.EntityId!.Value,
                RevisionId = revision.Id,
                Status = "Pending",
                CreatedAt = now
            });
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        _logger.LogInformation(
            "Review action {Action}: revision {RevisionId} ({EntityType}:{EntityId}) approved by {ReviewerId}.",
            "REVISION_APPROVED", revision.Id, revision.EntityType, revision.EntityId, reviewerId);

        return NoContent();
    }

    // POST /api/v1/review/revisions/{id}/request-changes
    [HttpPost("revisions/{id:guid}/request-changes")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> RequestChanges(
        Guid id,
        [FromBody] RejectRevisionRequest? request,
        CancellationToken ct) =>
        RecordRevisionFeedbackAsync(
            id,
            request,
            RevisionStatus.ChangesRequested,
            ReviewDecision.NeedsRevision,
            "REVISION_CHANGES_REQUESTED",
            ct);

    // POST /api/v1/review/revisions/{id}/reject (legacy alias)
    [HttpPost("revisions/{id:guid}/reject")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> RejectRevision(
        Guid id,
        [FromBody] RejectRevisionRequest? request,
        CancellationToken ct) =>
        RecordRevisionFeedbackAsync(
            id,
            request,
            RevisionStatus.Rejected,
            ReviewDecision.Rejected,
            "REVISION_REJECTED",
            ct);

    private async Task<IActionResult> RecordRevisionFeedbackAsync(
        Guid id,
        RejectRevisionRequest? request,
        RevisionStatus targetStatus,
        ReviewDecision decision,
        string auditAction,
        CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Comments))
        {
            throw new AppException("Review comments are required.", ErrorCodes.CommentsRequired, StatusCodes.Status400BadRequest);
        }

        if (request.Comments.Trim().Length > 2000)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["comments"] = ["Review comments cannot exceed 2000 characters."]
                });
        }

        var reviewerId = RequireReviewer();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.AcquireAdvisoryLockAsync($"rev-approve:{id}", ct);

        var revision = await _db.ContentRevisions
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision == null)
        {
            throw new NotFoundException("Revision", id);
        }

        if (revision.AuthorId == reviewerId)
        {
            throw new ForbiddenException("Reviewers cannot review revisions they authored.");
        }

        if (revision.Status != RevisionStatus.PendingReview)
        {
            throw new ConflictException(
                $"Only pending revisions can receive review feedback (current status: {revision.Status}).",
                ErrorCodes.RevisionNotPending);
        }

        revision.Status = targetStatus;

        _db.ContentReviews.Add(new ContentReview
        {
            RevisionId = revision.Id,
            ReviewerId = reviewerId,
            Decision = decision,
            Comments = request.Comments.Trim(),
            ReviewedAt = now
        });

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = reviewerId,
            Action = auditAction,
            Details = JsonSerializer.Serialize(new
            {
                revisionId = revision.Id,
                entityType = revision.EntityType,
                entityId = revision.EntityId,
                status = revision.Status.ToString(),
                revisionNumber = revision.RevisionNumber,
                correlationId = CorrelationContext.Current
            }, AuditJsonOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        _logger.LogInformation(
            "Review action {Action}: revision {RevisionId} ({EntityType}:{EntityId}) updated to {Status} by {ReviewerId}.",
            auditAction, revision.Id, revision.EntityType, revision.EntityId, targetStatus, reviewerId);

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
}
