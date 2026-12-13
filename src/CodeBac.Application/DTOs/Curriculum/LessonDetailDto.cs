using CodeBac.Application.DTOs.Glossary;
using CodeBac.Domain.Enums;

namespace CodeBac.Application.DTOs.Curriculum;

public record LessonDetailDto(
    Guid Id,
    Guid UnitId,
    string TitleAr,
    string TitleEn,
    string? Content,
    string? VideoUrl,
    SummaryDto? Summary,
    List<LearningResourceDto> Resources,
    List<GlossaryTermDto> GlossaryTerms,
    int ExerciseCount,
    ProgressStatus Status,
    string? TextbookReference = null,
    int? EstimatedDuration = null
);

