namespace CodeBac.Application.DTOs.Auth;

public record AuthResponseDto(
    Guid UserId,
    string Email,
    string FullName,
    string Role,
    string AccessToken);
