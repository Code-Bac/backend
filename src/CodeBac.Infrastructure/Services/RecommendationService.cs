using System.Data;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Deterministic, backend-only learning recommendation pipeline (Task D1).
/// Computes weak topics via <see cref="IWeakTopicService"/>, selects and ranks active
/// uncompleted candidate lessons from the same unit/lesson pool, and persists them
/// atomically into <c>LEARNING_RECOMMENDATIONS</c> with no external AI calls.
/// </summary>
public sealed class RecommendationService : IRecommendationService
{
    private readonly CodeBacDbContext _db;
    private readonly IWeakTopicService _weakTopics;
    private readonly AssessmentOptions _options;
    private readonly TimeProvider _timeProvider;

    public RecommendationService(
        CodeBacDbContext db,
        IWeakTopicService weakTopics,
        IOptions<AssessmentOptions> options,
        TimeProvider timeProvider)
    {
        _db = db;
        _weakTopics = weakTopics;
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<RecommendationDto>> RefreshRecommendationsAsync(
        Guid studentId,
        CancellationToken ct = default)
    {
        var maxCount = Math.Max(1, _options.Recommendations.MaxCount);

        // Acquire the per-student lock before computing weak topics and candidates so
        // overlapping quiz/mock-exam commits can never overwrite newer recommendations
        // with a stale pre-lock snapshot.
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('rec:' || {studentId}));", ct);

        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);
        var candidates = await BuildRankedCandidatesAsync(studentId, weakTopics, maxCount, ct);
        var baseNow = _timeProvider.GetUtcNow().UtcDateTime;

        var existing = await _db.LearningRecommendations
            .Where(r => r.StudentId == studentId)
            .ToListAsync(ct);

        var candidateByLesson = candidates.ToDictionary(c => c.LessonId);

        // Remove stale rows (completed lessons, resolved weak topics, or dropped below cap).
        var toRemove = existing.Where(r => !candidateByLesson.ContainsKey(r.LessonId)).ToList();
        if (toRemove.Count > 0)
        {
            _db.LearningRecommendations.RemoveRange(toRemove);
        }

        var existingByLesson = existing
            .Where(r => candidateByLesson.ContainsKey(r.LessonId))
            .ToDictionary(r => r.LessonId);

        var persisted = new List<RecommendationDto>(candidates.Count);

        for (var rank = 0; rank < candidates.Count; rank++)
        {
            var c = candidates[rank];
            // Monotonic descending CreatedAt preserves rank order under newest-first queries (C9).
            var createdAt = baseNow.AddMilliseconds(-rank);

            if (existingByLesson.TryGetValue(c.LessonId, out var row))
            {
                row.Reason = c.Reason;
                _db.Entry(row).Property(r => r.CreatedAt).CurrentValue = createdAt;
                persisted.Add(ToDto(row.Id, c, createdAt));
            }
            else
            {
                var fresh = new LearningRecommendation
                {
                    Id = Guid.NewGuid(),
                    StudentId = studentId,
                    LessonId = c.LessonId,
                    Reason = c.Reason,
                    CreatedAt = createdAt
                };
                _db.LearningRecommendations.Add(fresh);
                persisted.Add(ToDto(fresh.Id, c, createdAt));
            }
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return persisted;
    }

    private async Task<List<Candidate>> BuildRankedCandidatesAsync(
        Guid studentId,
        IReadOnlyList<WeakTopicDto> weakTopics,
        int maxCount,
        CancellationToken ct)
    {
        if (weakTopics.Count == 0)
        {
            return [];
        }

        var completedLessonIds = (await _db.Progresses
            .AsNoTracking()
            .Where(p => p.StudentId == studentId && p.Status == ProgressStatus.Completed)
            .Select(p => p.LessonId)
            .ToListAsync(ct))
            .ToHashSet();

        var unitIds = weakTopics.Select(w => w.UnitId).Distinct().ToList();

        var poolLessons = await _db.Lessons
            .AsNoTracking()
            .Where(l => unitIds.Contains(l.UnitId)
                        && !l.IsDeleted
                        && !l.Unit.IsDeleted
                        && !l.Unit.Subject.IsDeleted)
            .Select(l => new LessonPoolItem(
                l.Id,
                l.TitleAr,
                l.TitleEn,
                l.OrderIndex,
                l.UnitId,
                l.Unit.TitleAr,
                l.Unit.TitleEn,
                l.Unit.OrderIndex))
            .ToListAsync(ct);

        var poolByLesson = poolLessons.ToDictionary(l => l.LessonId);
        var poolByUnit = poolLessons
            .GroupBy(l => l.UnitId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(l => l.LessonOrderIndex).ThenBy(l => l.LessonId).ToList());

        var bestByLesson = new Dictionary<Guid, Candidate>();

        foreach (var wt in weakTopics)
        {
            var pct = Math.Round(wt.ErrorRate * 100m, 0, MidpointRounding.AwayFromZero);

            // 1. Direct weak lesson (if active and not completed)
            if (!completedLessonIds.Contains(wt.LessonId) &&
                poolByLesson.TryGetValue(wt.LessonId, out var direct))
            {
                var directCandidate = new Candidate(
                    direct.LessonId,
                    direct.LessonTitleAr,
                    direct.LessonTitleEn,
                    direct.UnitId,
                    direct.UnitTitleAr,
                    direct.UnitTitleEn,
                    IsDirectWeakLesson: true,
                    ErrorRate: wt.ErrorRate,
                    UnitOrderIndex: direct.UnitOrderIndex,
                    LessonOrderIndex: direct.LessonOrderIndex,
                    Reason: FormattableString.Invariant(
                        $"WEAK_TOPIC: {direct.LessonTitleEn} has {pct}% error rate ({wt.IncorrectAnswers}/{wt.AnsweredQuestions} incorrect). Review this lesson."));

                UpsertHigherPriority(bestByLesson, directCandidate);
            }

            // 2. Uncompleted reinforcement lessons from the same unit pool
            if (poolByUnit.TryGetValue(wt.UnitId, out var unitLessons))
            {
                foreach (var sibling in unitLessons)
                {
                    if (sibling.LessonId == wt.LessonId || completedLessonIds.Contains(sibling.LessonId))
                    {
                        continue;
                    }

                    var siblingCandidate = new Candidate(
                        sibling.LessonId,
                        sibling.LessonTitleAr,
                        sibling.LessonTitleEn,
                        sibling.UnitId,
                        sibling.UnitTitleAr,
                        sibling.UnitTitleEn,
                        IsDirectWeakLesson: false,
                        ErrorRate: wt.ErrorRate,
                        UnitOrderIndex: sibling.UnitOrderIndex,
                        LessonOrderIndex: sibling.LessonOrderIndex,
                        Reason: FormattableString.Invariant(
                            $"WEAK_UNIT_REINFORCEMENT: Related uncompleted lesson in '{sibling.UnitTitleEn}' ({wt.LessonTitleEn} error rate {pct}%)."));

                    UpsertHigherPriority(bestByLesson, siblingCandidate);
                }
            }
        }

        return bestByLesson.Values
            .OrderByDescending(c => c.IsDirectWeakLesson)
            .ThenByDescending(c => c.ErrorRate)
            .ThenBy(c => c.UnitOrderIndex)
            .ThenBy(c => c.LessonOrderIndex)
            .ThenBy(c => c.LessonId)
            .Take(maxCount)
            .ToList();
    }

    private static void UpsertHigherPriority(Dictionary<Guid, Candidate> map, Candidate candidate)
    {
        if (!map.TryGetValue(candidate.LessonId, out var existing) || IsHigherPriority(candidate, existing))
        {
            map[candidate.LessonId] = candidate;
        }
    }

    private static bool IsHigherPriority(Candidate a, Candidate b) =>
        a.IsDirectWeakLesson != b.IsDirectWeakLesson
            ? a.IsDirectWeakLesson
            : a.ErrorRate > b.ErrorRate;

    private static RecommendationDto ToDto(Guid recommendationId, Candidate c, DateTime createdAt) =>
        new(
            recommendationId,
            c.LessonId,
            c.LessonTitleAr,
            c.LessonTitleEn,
            c.UnitId,
            c.UnitTitleAr,
            c.UnitTitleEn,
            c.Reason,
            createdAt);

    private sealed record LessonPoolItem(
        Guid LessonId,
        string LessonTitleAr,
        string LessonTitleEn,
        int LessonOrderIndex,
        Guid UnitId,
        string UnitTitleAr,
        string UnitTitleEn,
        int UnitOrderIndex);

    private sealed record Candidate(
        Guid LessonId,
        string LessonTitleAr,
        string LessonTitleEn,
        Guid UnitId,
        string UnitTitleAr,
        string UnitTitleEn,
        bool IsDirectWeakLesson,
        decimal ErrorRate,
        int UnitOrderIndex,
        int LessonOrderIndex,
        string Reason);
}
