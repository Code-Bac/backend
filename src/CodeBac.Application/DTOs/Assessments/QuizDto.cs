namespace CodeBac.Application.DTOs.Assessments;

public record QuizDto(
    Guid Id,
    Guid LessonId,
    string Title,
    int MaxAttempts,
    string ScorePolicy,
    int QuestionCount);
