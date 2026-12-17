namespace CodeBac.Application.DTOs.Progress;

/// <summary>
/// One persisted personalized learning recommendation computed from the student's weak topics.
/// </summary>
public record RecommendationDto(
    Guid RecommendationId,
    Guid LessonId,
    string LessonTitleAr,
    string LessonTitleEn,
    Guid UnitId,
    string UnitTitleAr,
    string UnitTitleEn,
    string Reason,
    DateTime CreatedAt);

