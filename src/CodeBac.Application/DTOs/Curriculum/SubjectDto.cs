namespace CodeBac.Application.DTOs.Curriculum;

public record SubjectDto(
    Guid Id,
    string TitleAr,
    string TitleEn,
    string? Description,
    int TotalLessons,
    int CompletedLessons,
    decimal ProgressPercentage
);

