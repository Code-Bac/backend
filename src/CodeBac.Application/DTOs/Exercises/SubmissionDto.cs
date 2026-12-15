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

