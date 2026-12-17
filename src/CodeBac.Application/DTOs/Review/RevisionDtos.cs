using System.Text.Json;
using CodeBac.Domain.Enums;

namespace CodeBac.Application.DTOs.Review;

/// <summary>Row of <c>GET /api/v1/review/revisions</c>.</summary>
public record RevisionSummaryDto(
    Guid RevisionId,
    string EntityType,
    Guid? EntityId,
    string Status,
    Guid AuthorId,
    DateTime CreatedAt,
    int RevisionNumber = 1);

/// <summary>Field-level change between a published entity and a proposed revision snapshot.</summary>
public record RevisionFieldDiffDto(
    string Field,
    string ChangeType,
    JsonElement? Before,
    JsonElement? After);

/// <summary>Full revision detail with the raw JSON snapshot, review history, and field-level diff.</summary>
public record RevisionDetailDto(
    Guid RevisionId,
    string EntityType,
    Guid? EntityId,
    string Status,
    Guid AuthorId,
    string ContentSnapshot,
    DateTime CreatedAt,
    IReadOnlyList<RevisionReviewDto> Reviews,
    int RevisionNumber = 1,
    IReadOnlyList<RevisionFieldDiffDto>? Diff = null);

public record RevisionReviewDto(
    Guid ReviewerId,
    ReviewDecision Decision,
    string? Comments,
    DateTime ReviewedAt);

public record ApproveRevisionRequest(string? Comments);

public record RejectRevisionRequest(string? Comments);

/// <summary>Snapshot payload submitted for admin content creation/update.</summary>
public record ContentSnapshotRequest(System.Text.Json.JsonElement Snapshot);

/// <summary>Unified row of <c>GET /api/v1/admin/content/{type}</c> covering live, deleted, pending, and draft items.</summary>
public record AdminContentItemDto(
    Guid Id,
    string EntityType,
    string Title,
    string Status,
    bool IsDeleted,
    DateTime? DeletedAt,
    Guid? DeletedBy,
    Guid? RevisionId,
    int? RevisionNumber,
    DateTime CreatedAt);
