using System.ComponentModel.DataAnnotations;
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

/// <summary>Response of <c>GET /api/v1/users/me/linking-code</c> and regeneration.</summary>
public record LinkingCodeDto(
    string Code,
    DateTime CreatedAt,
    bool IsUsed,
    DateTime? RevokedAt = null,
    DateTime? ExpiresAt = null);

/// <summary>Body of <c>POST /api/v1/parent/link</c>.</summary>
public record LinkStudentRequest([Required] string LinkingCode);

/// <summary>A linked student shown in the parent portal.</summary>
public record ParentStudentDto(
    Guid StudentId,
    string FullName,
    int TotalPoints,
    int CurrentStreak,
    DateTime LinkedAt);
