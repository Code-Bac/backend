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

/// <summary>Full revision detail with the raw JSON snapshot and review history.</summary>
public record RevisionDetailDto(
    Guid RevisionId,
    string EntityType,
    Guid? EntityId,
    string Status,
    Guid AuthorId,
    string ContentSnapshot,
    DateTime CreatedAt,
    IReadOnlyList<RevisionReviewDto> Reviews,
    int RevisionNumber = 1);

public record RevisionReviewDto(
    Guid ReviewerId,
    ReviewDecision Decision,
    string? Comments,
    DateTime ReviewedAt);

public record ApproveRevisionRequest(string? Comments);

public record RejectRevisionRequest(string Comments);

/// <summary>Snapshot payload submitted for admin content creation/update.</summary>
public record ContentSnapshotRequest(System.Text.Json.JsonElement Snapshot);
