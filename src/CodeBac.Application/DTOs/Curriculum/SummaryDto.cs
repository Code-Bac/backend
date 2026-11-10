using CodeBac.Domain.Enums;

namespace CodeBac.Application.DTOs.Curriculum;

public record SummaryDto(
    Guid Id,
    Guid LessonId,
    SummaryScope Scope,
    string Content
);

