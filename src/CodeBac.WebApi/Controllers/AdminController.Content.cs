using System.Data;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

public partial class AdminController
{
    // GET /api/v1/admin/content/{type}?status=&page=1&pageSize=20
    // Unified admin/reviewer listing across published, soft-deleted, pending, and draft content items.
    [HttpGet("content/{type}")]
    [Authorize(Roles = "admin,reviewer")]
    public async Task<ActionResult<PagedResult<AdminContentItemDto>>> GetAdminContent(
        string type,
        [FromQuery] string? status = null,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var descriptor = _registry.Resolve(type);
        var normalizedStatus = string.IsNullOrWhiteSpace(status)
            ? "all"
            : status.Trim().ToLowerInvariant();

        if (normalizedStatus is not ("all" or "published" or "deleted" or "pending" or "draft"))
        {
            throw new ValidationAppException(
                $"Invalid status filter '{status}'. Allowed values: all, published, deleted, pending, draft.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["status"] = ["Status filter must be one of: all, published, deleted, pending, draft."]
                },
                ErrorCodes.ValidationError);
        }

        if (normalizedStatus is "published" or "deleted")
        {
            var livePage = await descriptor
                .QueryLiveForAdmin(
                    _db,
                    includePublished: normalizedStatus == "published",
                    includeDeleted: normalizedStatus == "deleted")
                .ToPagedResultAsync(page, pageSize, ct);

            return Ok(livePage);
        }

        if (normalizedStatus is "pending" or "draft")
        {
            var targetStatus = normalizedStatus == "pending"
                ? RevisionStatus.PendingReview
                : RevisionStatus.Draft;

            var revPage = await _db.ContentRevisions
                .AsNoTracking()
                .Where(r => r.EntityType == descriptor.CanonicalType && r.Status == targetStatus)
                .OrderByDescending(r => r.CreatedAt)
                .ThenByDescending(r => r.Id)
                .Select(r => new AdminRevisionRow(
                    r.Id,
                    r.EntityId,
                    r.Status,
                    r.RevisionNumber,
                    r.ContentSnapshot,
                    r.CreatedAt))
                .ToPagedResultAsync(page, pageSize, ct);

            var mappedRevs = revPage.Items
                .Select(r => MapRevisionItem(descriptor, r))
                .ToList();

            return Ok(new PagedResult<AdminContentItemDto>
            {
                Items = mappedRevs,
                TotalCount = revPage.TotalCount,
                Page = revPage.Page,
                PageSize = revPage.PageSize
            });
        }

        // status=all: merge-paginate live items (published + deleted) with pending & draft new-content revisions.
        const int maxMergedWindow = 5000;
        var offset = (long)(page - 1) * pageSize;
        var windowLong = (long)page * pageSize;
        if (windowLong > maxMergedWindow)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["page"] = [$"Deep pagination for status=all is limited to the first {maxMergedWindow} items."]
                },
                ErrorCodes.ValidationError);
        }
        var liveQuery = descriptor.QueryLiveForAdmin(_db, includePublished: true, includeDeleted: true);
        var openRevQuery = _db.ContentRevisions
            .AsNoTracking()
            .Where(r => r.EntityType == descriptor.CanonicalType
                        && r.EntityId == null
                        && (r.Status == RevisionStatus.PendingReview || r.Status == RevisionStatus.Draft));

        var totalLive = await liveQuery.CountAsync(ct);
        var totalRevs = await openRevQuery.CountAsync(ct);
        var totalCount = totalLive + totalRevs;

        if (offset >= totalCount || windowLong > int.MaxValue)
        {
            return Ok(new PagedResult<AdminContentItemDto>
            {
                Items = [],
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize
            });
        }

        var window = (int)windowLong;
        var liveTop = await liveQuery
            .Take(window)
            .ToListAsync(ct);

        var revTop = await openRevQuery
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Take(window)
            .Select(r => new AdminRevisionRow(
                r.Id,
                r.EntityId,
                r.Status,
                r.RevisionNumber,
                r.ContentSnapshot,
                r.CreatedAt))
            .ToListAsync(ct);

        var merged = liveTop
            .Concat(revTop.Select(r => MapRevisionItem(descriptor, r)))
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .ToList();

        return Ok(new PagedResult<AdminContentItemDto>
        {
            Items = merged,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        });
    }

    // POST /api/v1/admin/content/{type}?draft=false
    // Validates the snapshot and creates a revision only (EntityId = null); no live row is created before approval.
    [HttpPost("content/{type}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(typeof(RevisionSummaryDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<RevisionSummaryDto>> CreateAdminContent(
        string type,
        [FromBody] JsonElement body,
        [FromQuery] bool draft = false,
        CancellationToken ct = default)
    {
        var descriptor = _registry.Resolve(type);
        var snapshotJson = ExtractSnapshotJson(body);
        descriptor.ValidateSnapshot(snapshotJson, isCreate: true);

        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var status = draft ? RevisionStatus.Draft : RevisionStatus.PendingReview;

        var revision = new ContentRevision
        {
            EntityType = descriptor.CanonicalType,
            EntityId = null,
            RevisionNumber = 1,
            ContentSnapshot = snapshotJson,
            AuthorId = adminId,
            Status = status,
            CreatedAt = now
        };

        _db.ContentRevisions.Add(revision);
        AddRevisionAuditLog(adminId, "CONTENT_REVISION_CREATED", revision, descriptor.CanonicalType, now);

        await _db.SaveChangesAsync(ct);
        LogRevisionAction(adminId, "CONTENT_REVISION_CREATED", revision, descriptor.CanonicalType);

        return StatusCode(StatusCodes.Status201Created, ToRevisionSummaryDto(revision));
    }

    // PUT /api/v1/admin/content/{type}/{id}?draft=false
    // Validates the update snapshot against an active target entity and stores a revision only; live row stays unchanged until approval.
    [HttpPut("content/{type}/{id:guid}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(typeof(RevisionSummaryDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<RevisionSummaryDto>> UpdateAdminContent(
        string type,
        Guid id,
        [FromBody] JsonElement body,
        [FromQuery] bool draft = false,
        CancellationToken ct = default)
    {
        var descriptor = _registry.Resolve(type);
        var snapshotJson = ExtractSnapshotJson(body);
        descriptor.ValidateSnapshot(snapshotJson, isCreate: false);

        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var status = draft ? RevisionStatus.Draft : RevisionStatus.PendingReview;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        if (!await descriptor.ExistsActiveAsync(_db, id, ct))
        {
            throw new NotFoundException(descriptor.CanonicalType, id);
        }

        var revisionNumber = draft
            ? 1
            : await ContentRevisionHelper.AllocateNextRevisionNumberAsync(_db, descriptor.CanonicalType, id, ct);

        var revision = new ContentRevision
        {
            EntityType = descriptor.CanonicalType,
            EntityId = id,
            RevisionNumber = revisionNumber,
            ContentSnapshot = snapshotJson,
            AuthorId = adminId,
            Status = status,
            CreatedAt = now
        };

        _db.ContentRevisions.Add(revision);
        AddRevisionAuditLog(adminId, "CONTENT_REVISION_UPDATED", revision, descriptor.CanonicalType, now);

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        LogRevisionAction(adminId, "CONTENT_REVISION_UPDATED", revision, descriptor.CanonicalType);

        return StatusCode(StatusCodes.Status201Created, ToRevisionSummaryDto(revision));
    }

    // DELETE /api/v1/admin/content/{type}/{id}
    // Idempotent soft delete under advisory lock + transaction so concurrent calls preserve original metadata and audit once.
    [HttpDelete("content/{type}/{id:guid}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SoftDeleteAdminContent(
        string type,
        Guid id,
        CancellationToken ct = default)
    {
        var descriptor = _registry.Resolve(type);
        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ContentRevisionHelper.AcquireContentLockAsync(_db, descriptor.CanonicalType, id, ct);

        var result = await descriptor.SoftDeleteAsync(_db, id, adminId, now, ct);
        if (result == SoftDeleteResult.NotFound)
        {
            throw new NotFoundException(descriptor.CanonicalType, id);
        }

        if (result == SoftDeleteResult.Deleted)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = adminId,
                Action = "CONTENT_SOFT_DELETED",
                Details = JsonSerializer.Serialize(new
                {
                    entityType = descriptor.CanonicalType,
                    entityId = id,
                    deletedAt = now,
                    correlationId = CorrelationContext.Current
                }, SnapshotOptions),
                CreatedAt = now
            });

            await _db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        if (result == SoftDeleteResult.Deleted)
        {
            _logger.LogInformation(
                "Admin action {Action}: {EntityType}:{EntityId} soft-deleted by admin {AdminId}.",
                "CONTENT_SOFT_DELETED", descriptor.CanonicalType, id, adminId);
        }
        return NoContent();
    }

    // POST /api/v1/admin/content/{type}/{id}/restore
    // Idempotent restore under advisory lock + transaction so concurrent restores emit at most one audit entry.
    [HttpPost("content/{type}/{id:guid}/restore")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RestoreAdminContent(
        string type,
        Guid id,
        CancellationToken ct = default)
    {
        var descriptor = _registry.Resolve(type);
        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ContentRevisionHelper.AcquireContentLockAsync(_db, descriptor.CanonicalType, id, ct);

        var result = await descriptor.RestoreAsync(_db, id, ct);
        if (result == RestoreResult.NotFound)
        {
            throw new NotFoundException(descriptor.CanonicalType, id);
        }

        if (result == RestoreResult.Restored)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = adminId,
                Action = "CONTENT_RESTORED",
                Details = JsonSerializer.Serialize(new
                {
                    entityType = descriptor.CanonicalType,
                    entityId = id,
                    correlationId = CorrelationContext.Current
                }, SnapshotOptions),
                CreatedAt = now
            });

            await _db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        if (result == RestoreResult.Restored)
        {
            _logger.LogInformation(
                "Admin action {Action}: {EntityType}:{EntityId} restored by admin {AdminId}.",
                "CONTENT_RESTORED", descriptor.CanonicalType, id, adminId);
        }
        return NoContent();
    }

    // POST /api/v1/admin/revisions/{id}/submit
    // Transitions an author-owned Draft revision to PendingReview after validating its snapshot and allocating a monotonic revision number.
    [HttpPost("revisions/{id:guid}/submit")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<RevisionSummaryDto>> SubmitRevision(
        Guid id,
        CancellationToken ct = default)
    {
        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('rev-submit:' || {id}));", ct);

        var revision = await _db.ContentRevisions
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision is null)
        {
            throw new NotFoundException("Revision", id);
        }

        if (revision.AuthorId != adminId)
        {
            throw new ForbiddenException("Only the revision author can submit this draft.");
        }

        if (revision.Status != RevisionStatus.Draft)
        {
            throw new ConflictException(
                $"Only draft revisions can be submitted (current status: {revision.Status}).",
                ErrorCodes.RevisionNotPending);
        }

        ContentRevisionHelper.EnsureValidEntityId(revision.EntityId);
        var descriptor = _registry.Resolve(revision.EntityType);
        descriptor.ValidateSnapshot(revision.ContentSnapshot, isCreate: revision.EntityId is null);

        if (revision.EntityId.HasValue)
        {
            if (!await descriptor.ExistsActiveAsync(_db, revision.EntityId.Value, ct))
            {
                throw new NotFoundException(descriptor.CanonicalType, revision.EntityId.Value);
            }

            revision.RevisionNumber = await ContentRevisionHelper.AllocateNextRevisionNumberAsync(
                _db,
                descriptor.CanonicalType,
                revision.EntityId,
                ct,
                excludeRevisionId: revision.Id);
        }
        else
        {
            revision.RevisionNumber = 1;
        }

        revision.EntityType = descriptor.CanonicalType;
        revision.Status = RevisionStatus.PendingReview;

        AddRevisionAuditLog(adminId, "REVISION_SUBMITTED", revision, descriptor.CanonicalType, now);

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        LogRevisionAction(adminId, "REVISION_SUBMITTED", revision, descriptor.CanonicalType);

        return Ok(ToRevisionSummaryDto(revision));
    }

    // PUT /api/v1/admin/revisions/{id}
    // Revalidates and resubmits an author-owned revision in ChangesRequested state back to PendingReview.
    [HttpPut("revisions/{id:guid}")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<RevisionSummaryDto>> ResubmitRevision(
        Guid id,
        [FromBody] JsonElement body,
        CancellationToken ct = default)
    {
        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var snapshotJson = ExtractSnapshotJson(body);

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('rev-submit:' || {id}));", ct);

        var revision = await _db.ContentRevisions
            .FirstOrDefaultAsync(r => r.Id == id, ct);

        if (revision is null)
        {
            throw new NotFoundException("Revision", id);
        }

        if (revision.AuthorId != adminId)
        {
            throw new ForbiddenException("Only the revision author can resubmit this revision.");
        }

        if (revision.Status != RevisionStatus.ChangesRequested)
        {
            throw new ConflictException(
                $"Only revisions with changes requested can be resubmitted (current status: {revision.Status}).",
                ErrorCodes.RevisionNotPending);
        }

        ContentRevisionHelper.EnsureValidEntityId(revision.EntityId);
        var descriptor = _registry.Resolve(revision.EntityType);
        descriptor.ValidateSnapshot(snapshotJson, isCreate: revision.EntityId is null);

        if (revision.EntityId.HasValue && !await descriptor.ExistsActiveAsync(_db, revision.EntityId.Value, ct))
        {
            throw new NotFoundException(descriptor.CanonicalType, revision.EntityId.Value);
        }

        revision.ContentSnapshot = snapshotJson;
        revision.EntityType = descriptor.CanonicalType;
        revision.Status = RevisionStatus.PendingReview;

        AddRevisionAuditLog(adminId, "REVISION_RESUBMITTED", revision, descriptor.CanonicalType, now);

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        LogRevisionAction(adminId, "REVISION_RESUBMITTED", revision, descriptor.CanonicalType);

        return Ok(ToRevisionSummaryDto(revision));
    }

    private void AddRevisionAuditLog(
        Guid adminId,
        string action,
        ContentRevision revision,
        string entityType,
        DateTime now) =>
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = action,
            Details = JsonSerializer.Serialize(new
            {
                revisionId = revision.Id,
                entityType,
                entityId = revision.EntityId,
                status = revision.Status.ToString(),
                revisionNumber = revision.RevisionNumber,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });

    private void LogRevisionAction(Guid adminId, string action, ContentRevision revision, string entityType) =>
        _logger.LogInformation(
            "Admin action {Action}: revision {RevisionId} ({EntityType}:{EntityId}) status {Status} by admin {AdminId}.",
            action, revision.Id, entityType, revision.EntityId, revision.Status, adminId);

    private static RevisionSummaryDto ToRevisionSummaryDto(ContentRevision revision) =>
        new(
            revision.Id,
            revision.EntityType,
            revision.EntityId,
            revision.Status.ToString(),
            revision.AuthorId,
            revision.CreatedAt,
            revision.RevisionNumber);

    private Guid RequireAdmin()
    {
        if (!_currentUser.IsAuthenticated || _currentUser.UserId == Guid.Empty)
        {
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);
        }

        return _currentUser.UserId;
    }

    private static string ExtractSnapshotJson(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["snapshot"] = ["Request body must be a JSON object."]
                },
                ErrorCodes.ValidationError);
        }

        var propertyCount = 0;
        foreach (var _ in body.EnumerateObject())
        {
            propertyCount++;
            if (propertyCount > 1)
            {
                break;
            }
        }

        if (propertyCount == 1 && body.TryGetProperty("snapshot", out var inner))
        {
            if (inner.ValueKind != JsonValueKind.Object)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["snapshot"] = ["The 'snapshot' wrapper property must be a JSON object."]
                    },
                    ErrorCodes.ValidationError);
            }

            return inner.GetRawText();
        }

        return body.GetRawText();
    }

    private sealed record AdminRevisionRow(
        Guid Id,
        Guid? EntityId,
        RevisionStatus Status,
        int RevisionNumber,
        string ContentSnapshot,
        DateTime CreatedAt);

    private static AdminContentItemDto MapRevisionItem(IContentTypeDescriptor descriptor, AdminRevisionRow rev) =>
        new(
            Id: rev.EntityId ?? rev.Id,
            EntityType: descriptor.CanonicalType,
            Title: descriptor.ExtractSnapshotTitle(rev.ContentSnapshot),
            Status: rev.Status == RevisionStatus.PendingReview ? "pending" : "draft",
            IsDeleted: false,
            DeletedAt: null,
            DeletedBy: null,
            RevisionId: rev.Id,
            RevisionNumber: rev.RevisionNumber,
            CreatedAt: rev.CreatedAt);
}
