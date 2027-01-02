using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Services;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Services;

public sealed class LessonCompletionService : ILessonCompletionService
{
    private readonly CodeBacDbContext _db;
    private readonly IPointsService _points;
    private readonly ILogger<LessonCompletionService> _logger;

    public LessonCompletionService(
        CodeBacDbContext db,
        IPointsService points,
        ILogger<LessonCompletionService> logger)
    {
        _db = db;
        _points = points;
        _logger = logger;
    }

    public async Task<LessonProgressResult?> SyncAfterExerciseSubmissionAsync(
        Guid studentId,
        Guid exerciseId,
        DateTime now,
        CancellationToken ct = default)
    {
        var lessonId = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .Where(e => e.Id == exerciseId)
            .Select(e => (Guid?)e.LessonId)
            .FirstOrDefaultAsync(ct);

        if (lessonId is null)
        {
            return null;
        }

        // Serialize progress row evaluation per (student, lesson) so concurrent submissions
        // across different exercises in the same lesson cannot race on UX_PROGRESS_student_lesson.
        await _db.AcquireAdvisoryLockAsync($"progress:{studentId}:{lessonId.Value}", ct);

        var exerciseIds = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .Where(e => e.LessonId == lessonId.Value)
            .Select(e => e.Id)
            .ToListAsync(ct);

        if (exerciseIds.Count == 0)
        {
            return null;
        }

        var consumedRows = await _db.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId
                        && exerciseIds.Contains(s.ExerciseId)
                        && s.AttemptNumber != null)
            .Select(s => new { s.ExerciseId, s.IsCorrect })
            .ToListAsync(ct);

        var submissionsByExercise = consumedRows
            .GroupBy(r => r.ExerciseId)
            .ToDictionary(
                g => g.Key,
                g => (Attempts: g.Count(), HasCorrect: g.Any(x => x.IsCorrect)));

        var states = new List<ExerciseState>(exerciseIds.Count);
        foreach (var exId in exerciseIds)
        {
            var stats = submissionsByExercise.GetValueOrDefault(exId);
            states.Add(Exercise.DeriveState(stats.Attempts, stats.HasCorrect));
        }

        var evaluation = LessonCompletionCalculator.Evaluate(states);
        await UpsertProgressAsync(studentId, lessonId.Value, evaluation.Status, evaluation.CompletionPercentage, now, ct);

        var bonusAwarded = 0;
        if (evaluation.ShouldAwardLessonBonus)
        {
            bonusAwarded = await _points.AwardOnceAsync(
                studentId,
                PointsConstants.LessonCompletionPoints,
                PointsConstants.LessonCompletionReason(lessonId.Value),
                now,
                ct);
        }

        return new LessonProgressResult(evaluation.Status, evaluation.CompletionPercentage, bonusAwarded);
    }

    public async Task<LessonProgressResult> UpdateManualLessonProgressAsync(
        Guid studentId,
        Guid lessonId,
        ProgressStatus targetStatus,
        DateTime now,
        CancellationToken ct = default)
    {
        if (!Enum.IsDefined(targetStatus))
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["status"] = ["Progress status must be one of: NotStarted, InProgress, Completed."]
                });
        }

        var lessonExists = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(l => l.Id == lessonId, ct);

        if (!lessonExists)
        {
            throw new NotFoundException("Lesson", lessonId);
        }

        var exerciseCount = await _db.Exercises
            .CountAsync(e => e.LessonId == lessonId && !e.IsDeleted, ct);

        if (exerciseCount > 0)
        {
            throw new ConflictException(
                "Manual completion is not permitted for lessons containing exercises.",
                ErrorCodes.ExercisesRequired);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.AcquireAdvisoryLockAsync($"progress:{studentId}:{lessonId}", ct);

        decimal? percentage = targetStatus switch
        {
            ProgressStatus.Completed => 100.0m,
            ProgressStatus.NotStarted => 0.0m,
            _ => null
        };
        var progress = await UpsertProgressAsync(studentId, lessonId, targetStatus, percentage, now, ct);

        var pointsAwarded = 0;
        if (targetStatus == ProgressStatus.Completed)
        {
            pointsAwarded = await _points.AwardOnceAsync(
                studentId,
                PointsConstants.LessonCompletionPoints,
                PointsConstants.LessonCompletionReason(lessonId),
                now,
                ct);
        }

        await tx.CommitAsync(ct);

        if (pointsAwarded > 0)
        {
            PointsService.LogAwarded(_logger, studentId, pointsAwarded, "lesson_completion");
        }

        return new LessonProgressResult(progress.Status, progress.CompletionPercentage, pointsAwarded);
    }

    private async Task<Progress> UpsertProgressAsync(
        Guid studentId,
        Guid lessonId,
        ProgressStatus status,
        decimal? completionPercentage,
        DateTime now,
        CancellationToken ct)
    {
        var progress = await _db.Progresses
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lessonId, ct);

        if (progress is null)
        {
            progress = new Progress
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                LessonId = lessonId,
                Status = status,
                CompletionPercentage = completionPercentage ?? 0.0m,
                LastAccessedAt = now,
                CreatedAt = now
            };
            _db.Progresses.Add(progress);
        }
        else
        {
            progress.Status = status;
            if (completionPercentage.HasValue)
            {
                progress.CompletionPercentage = completionPercentage.Value;
            }
            progress.LastAccessedAt = now;
        }

        await _db.SaveChangesAsync(ct);
        return progress;
    }
}

