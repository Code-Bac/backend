namespace CodeBac.Application.DTOs.Curriculum;

public record UnitDto(
    Guid Id,
    Guid SubjectId,
    string TitleAr,
    string TitleEn,
    string? Description,
    int OrderIndex,
    List<LessonSummaryDto> Lessons
);

