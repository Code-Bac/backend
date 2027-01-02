using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record LoginDto(
    [property: Required, EmailAddress, MaxLength(256)] string Email,
    [property: Required, MaxLength(128)] string Password);
