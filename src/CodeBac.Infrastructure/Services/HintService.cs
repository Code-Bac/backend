using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Services;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ExerciseHintResponseDto = CodeBac.Application.DTOs.Exercises.HintResponseDto;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Implements the two-step progressive hint ledger (<c>STUDENT_HINT_CONSUMPTIONS</c>):
/// reserves an active slot under an exercise-scoped advisory lock, tries AI
/// <c>/internal/hint</c> first with authored <c>HINTS</c> fallback, refunds on total failure
/// (<c>503 AI_UNAVAILABLE</c>), and enforces a strict limit of 2 consumed hints.
/// </summary>
public sealed class HintService : IHintService
{
    private readonly CodeBacDbContext _db;
    private readonly IAiService _aiService;
    private readonly ILogger<HintService> _logger;

    public HintService(
        CodeBacDbContext db,
        IAiService aiService,
        ILogger<HintService> logger)
    {
        _db = db;
        _aiService = aiService;
        _logger = logger;
    }

    public Task<int> GetHintsUsedCountAsync(
        Guid studentId,
        Guid exerciseId,
        CancellationToken ct = default) =>
        _db.StudentHintConsumptions
            .AsNoTracking()
            .CountAsync(
                c => c.StudentId == studentId
                     && c.ExerciseId == exerciseId
                     && c.Status == HintConsumptionStatus.Consumed,
                ct);

    public async Task<ExerciseHintResponseDto> RequestHintAsync(
        Guid studentId,
        Guid exerciseId,
        string? idempotencyKey,
        CancellationToken ct = default)
    {
        var exercise = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(e => e.Id == exerciseId, ct);

        if (exercise is null)
        {
            throw new NotFoundException("Exercise", exerciseId);
        }

        var (reservationId, hintNumber) = await ReserveSlotAsync(
            studentId,
            exerciseId,
            string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
            ct);

        try
        {
            var (content, isFallback) = await ResolveHintContentAsync(studentId, exercise, hintNumber, ct);

            if (string.IsNullOrWhiteSpace(content))
            {
                throw new ServiceUnavailableException(
                    "AI hint service is unavailable and no authored hint exists for this step.",
                    ErrorCodes.AiUnavailable);
            }

            var now = DateTime.UtcNow;
            var consumedCount = await FinalizeConsumedAsync(
                reservationId, studentId, exercise.LessonId, exerciseId, content, now, ct);

            return new ExerciseHintResponseDto(
                hintNumber,
                content,
                Math.Max(0, StudentHintConsumption.MaxHints - consumedCount),
                isFallback);
        }
        catch
        {
            await RefundReservationAsync(reservationId);
            throw;
        }
    }

    private async Task<(Guid ReservationId, int HintNumber)> ReserveSlotAsync(
        Guid studentId,
        Guid exerciseId,
        string? idempotencyKey,
        CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        await _db.AcquireAdvisoryLockAsync($"hint:{studentId}:{exerciseId}", ct);

        // Reclaim stale Pending reservations (> 3 minutes old) left behind by crashes/restarts.
        var staleCutoff = DateTime.UtcNow.AddMinutes(-3);
        await _db.StudentHintConsumptions
            .Where(c => c.StudentId == studentId
                        && c.ExerciseId == exerciseId
                        && c.Status == HintConsumptionStatus.Pending
                        && c.CreatedAt < staleCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, HintConsumptionStatus.Refunded), ct);

        var activeNumbers = await _db.StudentHintConsumptions
            .AsNoTracking()
            .Where(c => c.StudentId == studentId
                        && c.ExerciseId == exerciseId
                        && (c.Status == HintConsumptionStatus.Pending
                            || c.Status == HintConsumptionStatus.Consumed))
            .Select(c => c.HintNumber)
            .ToListAsync(ct);

        var nextNumber = HintAllocationRules.GetNextHintNumber(activeNumbers);
        if (nextNumber is null)
        {
            throw new ConflictException(
                $"Maximum {StudentHintConsumption.MaxHints} hints reached for this exercise.",
                ErrorCodes.HintLimitReached,
                new Dictionary<string, object?>
                {
                    ["hintsUsed"] = activeNumbers.Count,
                    ["maxHints"] = StudentHintConsumption.MaxHints
                });
        }

        var reservation = new StudentHintConsumption
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExerciseId = exerciseId,
            HintNumber = nextNumber.Value,
            Status = HintConsumptionStatus.Pending,
            IdempotencyKey = idempotencyKey,
            CreatedAt = DateTime.UtcNow
        };

        _db.StudentHintConsumptions.Add(reservation);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return (reservation.Id, nextNumber.Value);
    }

    private async Task<(string? Content, bool IsFallback)> ResolveHintContentAsync(
        Guid studentId,
        Exercise exercise,
        int hintNumber,
        CancellationToken ct)
    {
        var latestCode = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId && s.ExerciseId == exercise.Id)
            .OrderByDescending(s => s.SubmittedAt)
            .Select(s => s.SubmittedCode)
            .FirstOrDefaultAsync(ct);

        var protectedSolutions = string.IsNullOrWhiteSpace(exercise.SolutionCode)
            ? Array.Empty<string>()
            : [exercise.SolutionCode];

        try
        {
            var aiHint = await _aiService.GetHintAsync(
                new HintRequestDto(
                    exercise.Description,
                    latestCode,
                    hintNumber,
                    "python",
                    ReplyLanguage: "ar"),
                ct);

            if (!aiHint.IsFallback && !string.IsNullOrWhiteSpace(aiHint.Hint))
            {
                if (SolutionLeakGuard.ContainsBlockedSolution(aiHint.Hint, protectedSolutions))
                {
                    _logger.LogWarning(
                        "AI hint response for exercise {ExerciseId} hint #{HintNumber} was blocked by solution-leak guard; checking authored fallback.",
                        exercise.Id,
                        hintNumber);
                }
                else
                {
                    return (aiHint.Hint, IsFallback: false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "AI hint request failed for exercise {ExerciseId} hint #{HintNumber}; checking authored fallback.",
                exercise.Id,
                hintNumber);
        }

        var authoredContent = await _db.Hints
            .AsNoTracking()
            .Where(h => h.ExerciseId == exercise.Id && h.HintNumber == hintNumber)
            .Select(h => h.Content)
            .FirstOrDefaultAsync(ct);

        return string.IsNullOrWhiteSpace(authoredContent)
            ? (null, IsFallback: true)
            : (authoredContent, IsFallback: true);
    }

    private async Task<int> FinalizeConsumedAsync(
        Guid reservationId,
        Guid studentId,
        Guid lessonId,
        Guid exerciseId,
        string content,
        DateTime now,
        CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var updated = await _db.StudentHintConsumptions
            .Where(c => c.Id == reservationId && c.Status == HintConsumptionStatus.Pending)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, HintConsumptionStatus.Consumed)
                .SetProperty(c => c.ConsumedAt, now), ct);

        if (updated == 0)
        {
            throw new ConflictException("Hint reservation is no longer active.", ErrorCodes.Conflict);
        }

        _db.AiInteractions.Add(new AiInteraction
        {
            StudentId = studentId,
            LessonId = lessonId,
            InteractionType = AiInteractionType.Hint,
            Prompt = $"HINT_REQUEST:{exerciseId}",
            Response = content,
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);

        var consumedCount = await _db.StudentHintConsumptions
            .AsNoTracking()
            .CountAsync(
                c => c.StudentId == studentId
                     && c.ExerciseId == exerciseId
                     && c.Status == HintConsumptionStatus.Consumed,
                ct);

        await tx.CommitAsync(ct);
        return consumedCount;
    }

    private async Task RefundReservationAsync(Guid reservationId)
    {
        try
        {
            await _db.StudentHintConsumptions
                .Where(c => c.Id == reservationId && c.Status == HintConsumptionStatus.Pending)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(c => c.Status, HintConsumptionStatus.Refunded), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refund pending hint reservation {ReservationId}.", reservationId);
        }
    }
}

