using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record VerifyEmailDto
{
    [Required]
    public Guid UserId { get; init; }

    [Required]
    public string Token { get; init; } = string.Empty;
}

