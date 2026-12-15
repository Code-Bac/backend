namespace CodeBac.Application.DTOs.Exercises;

public record SubmitExerciseRequest(
    string Code
);

public record TestCaseResultDto(
    Guid TestCaseId,
    bool Passed,
    string ExecutionStatus,
    string? ActualOutput,
    string? ExpectedOutput,
    string? Error,
    long ExecutionTimeMs,
    bool IsHidden
);

public record SubmissionResultDto(
    Guid SubmissionId,
    int? AttemptNumber,
    string Status,
    bool IsCorrect,
    int PointsAwarded,
    int SubmissionsRemaining,
    List<TestCaseResultDto> TestCaseResults,
    string ExerciseStatus = "NotStarted"
);

public record ReferenceSolutionDto(
    Guid ExerciseId,
    string SolutionCode
);

/// <summary>
/// One item in a student's own submission history for an exercise (never includes hidden test data).
/// </summary>
public record SubmissionHistoryItemDto(
    Guid SubmissionId,
    Guid ExerciseId,
    int? AttemptNumber,
    string Status,
    bool IsCorrect,
    string SubmittedCode,
    string ReviewState,
    DateTime SubmittedAt
);

