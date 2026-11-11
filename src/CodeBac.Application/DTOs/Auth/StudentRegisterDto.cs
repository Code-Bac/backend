using CodeBac.Domain.Enums;

namespace CodeBac.Application.DTOs.Auth;

public record StudentRegisterDto(
    string FullName,
    string Email,
    string Password,
    GenderType? Gender);
