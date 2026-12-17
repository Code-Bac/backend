using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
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
        var offset = (long)(page - 1) * pageSize;
        var windowLong = (long)page * pageSize;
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
