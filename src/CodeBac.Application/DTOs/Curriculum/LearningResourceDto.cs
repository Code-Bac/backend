namespace CodeBac.Application.DTOs.Curriculum;

public record LearningResourceDto(
    Guid Id,
    Guid LessonId,
    string ResourceType,
    string Url,
    string? Caption
);

