namespace CodeBac.Application.DTOs.Review;

/// <summary>Row of <c>GET /api/v1/admin/audit-log</c>.</summary>
public record AuditLogDto(
    Guid LogId,
    Guid? UserId,
    string? UserEmail,
    string Action,
    string? Details,
    string? CorrelationId,
    DateTime CreatedAt);

