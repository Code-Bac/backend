using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record ChangePasswordDto
{
    [Required, MaxLength(128)]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required, MaxLength(128)]
    public string NewPassword { get; init; } = string.Empty;

    [MaxLength(128)]
    public string? ConfirmPassword { get; init; }
}
