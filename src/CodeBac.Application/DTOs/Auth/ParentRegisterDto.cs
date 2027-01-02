using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record ParentRegisterDto
{
    [Required, MaxLength(100)]
    public string FullName { get; init; } = string.Empty;

    [Required, EmailAddress, MaxLength(256)]
    public string Email { get; init; } = string.Empty;

    [Required, MaxLength(128)]
    public string Password { get; init; } = string.Empty;

    [Required, MaxLength(128)]
    public string ConfirmPassword { get; init; } = string.Empty;

    [Required, MaxLength(32)]
    public string LinkingCode { get; init; } = string.Empty;
}
