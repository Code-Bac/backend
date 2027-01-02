using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record ResetPasswordDto(
    [property: Required, EmailAddress, MaxLength(256)] string Email,
    [property: Required, MaxLength(2048)] string Token,
    [property: Required, MaxLength(128)] string NewPassword);
