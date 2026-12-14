using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record ChangePasswordDto
{
    [Required]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required]
    public string NewPassword { get; init; } = string.Empty;

    public string? ConfirmPassword { get; init; }
}

