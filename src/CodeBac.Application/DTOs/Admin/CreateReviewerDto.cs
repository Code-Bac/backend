namespace CodeBac.Application.DTOs.Admin;

/// <summary>Request body for <c>POST /api/v1/admin/reviewers</c>.</summary>
public record CreateReviewerRequest(string FullName, string Email, string Password);

/// <summary>Created reviewer summary returned by <c>POST /api/v1/admin/reviewers</c>.</summary>
public record ReviewerAccountDto(
    Guid UserId,
    string FullName,
    string Email,
    string Role,
    bool IsActive,
    DateTime CreatedAt);

