using System.Text.Json.Serialization;
using CodeBac.Domain.Enums;

namespace CodeBac.Application.DTOs.Progress;

/// <summary>Response of <c>GET /api/v1/users/me</c> with role-aware student fields.</summary>
public record UserProfileDto(
    Guid UserId,
    string FullName,
    string Email,
    string Role,
    GenderType? Gender,
    bool EmailVerified,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalPoints,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? LeaderboardOptIn,
    DateTime CreatedAt);

/// <summary>Body of <c>PUT /api/v1/users/profile</c>. Null fields are left unchanged.</summary>
public record UpdateProfileRequest(
    string? FullName,
    GenderType? Gender,
    bool? LeaderboardOptIn);

/// <summary>Response of <c>GET /api/v1/users/me/linking-code</c>.</summary>
public record LinkingCodeDto(string Code, DateTime CreatedAt, bool IsUsed);
