namespace CodeBac.Application.DTOs.Admin;

/// <summary>Row of <c>GET /api/v1/admin/users</c>.</summary>
public record AdminUserDto(
    Guid UserId,
    string FullName,
    string Email,
    string Role,
    bool EmailVerified,
    bool IsActive,
    int TotalPoints,
    DateTime CreatedAt,
    string Status = "active");

/// <summary>Body of <c>PATCH /api/v1/admin/users/{id}/status</c>.</summary>
public record UpdateUserStatusRequest(bool IsActive);

