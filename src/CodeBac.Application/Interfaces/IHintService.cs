using CodeBac.Application.DTOs.Exercises;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Two-step progressive hint allocator backed by <c>STUDENT_HINT_CONSUMPTIONS</c>.
/// </summary>
public interface IHintService
{
    Task<HintResponseDto> RequestHintAsync(
        Guid studentId,
        Guid exerciseId,
        string? idempotencyKey,
        CancellationToken ct = default);

    Task<int> GetHintsUsedCountAsync(
        Guid studentId,
        Guid exerciseId,
        CancellationToken ct = default);
}

