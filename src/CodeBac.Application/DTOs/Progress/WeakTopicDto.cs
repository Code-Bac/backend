namespace CodeBac.Application.DTOs.Progress;

/// <summary>
/// A lesson flagged as a weak topic by the diagnostic calculator (Task BE-12):
/// error rate at or above the configured threshold with a meaningful sample size.
/// </summary>
public record WeakTopicDto(
    Guid UnitId,
    string UnitTitleAr,
    string UnitTitleEn,
    Guid LessonId,
    string LessonTitleAr,
    string LessonTitleEn,
    int AnsweredQuestions,
    int IncorrectAnswers,
    decimal ErrorRate);
