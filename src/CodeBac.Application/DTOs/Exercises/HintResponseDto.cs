namespace CodeBac.Application.DTOs.Exercises;

/// <summary>
/// Response of <c>POST /api/v1/exercises/{id}/hints</c> (Socratic hint allocator, Task BE-10).
/// </summary>
public record HintResponseDto(
    int HintNumber,
    string Content,
    int HintsRemaining);
