namespace CodeBac.Application.DTOs.Auth;

public record ParentRegisterDto(
    string FullName,
    string Email,
    string Password,
    string LinkingCode);
