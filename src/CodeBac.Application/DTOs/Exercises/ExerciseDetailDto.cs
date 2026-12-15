namespace CodeBac.Application.DTOs.Exercises;

public record VisibleTestCaseDto(
    Guid TestCaseId,
    string Input,
    string ExpectedOutput,
    int OrderIndex
);

public record ExerciseDetailDto(
    Guid ExerciseId,
    Guid LessonId,
    string Title,
    string Description,
    string? StarterCode,
    int OrderIndex,
    int SubmissionsUsed,
    int SubmissionsRemaining,
    bool IsSolved,
    List<VisibleTestCaseDto> TestCases,
    string? Difficulty = null,
    string Status = "NotStarted",
    int HintsUsed = 0
);

