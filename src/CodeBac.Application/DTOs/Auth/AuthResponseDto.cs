namespace CodeBac.Application.DTOs.Auth;

public record AuthResponseDto(
    string AccessToken,
    int ExpiresIn,
    AuthUserDto User,
    AuthStreakDto Streak);

public record AuthUserDto(
    Guid Id,
    string FullName,
    string Role);

public record AuthStreakDto(
    int Current,
    int Longest);
