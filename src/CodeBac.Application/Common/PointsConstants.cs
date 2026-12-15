namespace CodeBac.Application.Common;

public static class PointsConstants
{
    public const int ExerciseSolvedPoints = 20;
    public const int LessonCompletionPoints = 10;

    public static string ExerciseSolvedReason(Guid exerciseId) => $"exercise:{exerciseId}";
    public static string LessonCompletionReason(Guid lessonId) => $"lesson:{lessonId}";
}

