using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record ParentRegisterDto
{
    [Required]
    public string FullName { get; init; } = string.Empty;

    [Required, EmailAddress]
    public string Email { get; init; } = string.Empty;

    [Required]
    public string Password { get; init; } = string.Empty;

    [Required]
    public string ConfirmPassword { get; init; } = string.Empty;

    [Required]
    public string LinkingCode { get; init; } = string.Empty;
}
