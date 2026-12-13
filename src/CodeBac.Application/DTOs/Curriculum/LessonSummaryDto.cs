using CodeBac.Domain.Enums;

namespace CodeBac.Application.DTOs.Curriculum;

public record LessonSummaryDto(
    Guid Id,
    string TitleAr,
    string TitleEn,
    int OrderIndex,
    ProgressStatus Status,
    bool HasExercises,
    string? TextbookReference = null,
    int? EstimatedDuration = null
);

