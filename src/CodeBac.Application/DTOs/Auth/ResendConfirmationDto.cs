using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.DTOs.Auth;

public record ResendConfirmationDto(
    [property: Required, EmailAddress, MaxLength(256)] string Email);
