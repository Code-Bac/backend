using CodeBac.Application.DTOs.Gamification;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Builds the canonical <see cref="ProgressOverviewDto"/> shared by student progress and parent dashboard endpoints.
/// </summary>
public sealed class ProgressOverviewService : IProgressOverviewService
{
    private readonly CodeBacDbContext _db;

    public ProgressOverviewService(CodeBacDbContext db)
    {
        _db = db;
    }

    public async Task<ProgressOverviewDto> GetOverviewAsync(Guid studentId, CancellationToken ct = default)
    {
        var units = await _db.Units
            .AsNoTracking()
            .WhereActive()
            .OrderBy(u => u.Subject.CreatedAt)
            .ThenBy(u => u.SubjectId)
            .ThenBy(u => u.OrderIndex)
            .ThenBy(u => u.Id)
            .Select(u => new
            {
                u.Id,
                u.SubjectId,
                u.TitleAr,
                u.TitleEn,
                u.OrderIndex
            })
            .ToListAsync(ct);

        var lessonCountsByUnit = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .GroupBy(l => l.UnitId)
            .Select(g => new { UnitId = g.Key, TotalLessons = g.Count() })
            .ToDictionaryAsync(x => x.UnitId, x => x.TotalLessons, ct);

        var progressRows = await _db.Progresses
            .AsNoTracking()
            .Where(p => p.StudentId == studentId
                        && !p.Lesson.IsDeleted
                        && !p.Lesson.Unit.IsDeleted
                        && !p.Lesson.Unit.Subject.IsDeleted)
            .GroupBy(p => new { p.Lesson.UnitId, p.Status })
            .Select(g => new { g.Key.UnitId, g.Key.Status, Count = g.Count() })
            .ToListAsync(ct);

        var progressLookup = progressRows.ToDictionary(
            x => (x.UnitId, x.Status),
            x => x.Count);

        var unitDtos = new List<UnitProgressDto>(units.Count);
        var totalLessons = 0;
        var completedLessons = 0;
        var inProgressLessons = 0;

        foreach (var unit in units)
        {
            var unitTotal = lessonCountsByUnit.GetValueOrDefault(unit.Id);
            var unitCompleted = progressLookup.GetValueOrDefault((unit.Id, ProgressStatus.Completed));
            var unitInProgress = progressLookup.GetValueOrDefault((unit.Id, ProgressStatus.InProgress));
            var unitPercentage = unitTotal > 0
                ? Math.Round(unitCompleted * 100.0m / unitTotal, 1)
                : 0m;

            unitDtos.Add(new UnitProgressDto(
                unit.Id,
                unit.SubjectId,
                unit.TitleAr,
                unit.TitleEn,
                unit.OrderIndex,
                unitTotal,
                unitCompleted,
                unitInProgress,
                unitPercentage));

            totalLessons += unitTotal;
            completedLessons += unitCompleted;
            inProgressLessons += unitInProgress;
        }

        var overallCompletion = totalLessons > 0
            ? Math.Round(completedLessons * 100.0m / totalLessons, 1)
            : 0m;

        var totalPoints = await _db.StudentProfiles
            .AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .Select(p => (int?)p.TotalPoints)
            .FirstOrDefaultAsync(ct) ?? 0;

        var streak = await _db.Streaks
            .AsNoTracking()
            .Where(s => s.StudentId == studentId)
            .Select(s => new { s.CurrentStreak, s.LongestStreak })
            .FirstOrDefaultAsync(ct);

        var allBadges = await _db.Badges
            .AsNoTracking()
            .OrderBy(b => b.PointsThreshold)
            .ThenBy(b => b.Id)
            .ToListAsync(ct);

        var earnedAt = await _db.StudentBadges
            .AsNoTracking()
            .Where(sb => sb.StudentId == studentId)
            .ToDictionaryAsync(sb => sb.BadgeId, sb => sb.EarnedAt, ct);

        var earnedBadges = new List<GamificationBadgeDto>();
        GamificationBadgeDto? currentBadge = null;
        int? nextThreshold = null;

        foreach (var badge in allBadges)
        {
            if (earnedAt.TryGetValue(badge.Id, out var earned))
            {
                var dto = new GamificationBadgeDto(
                    badge.Id,
                    badge.Title,
                    badge.Description,
                    badge.Level.ToString(),
                    badge.PointsThreshold,
                    earned);
                earnedBadges.Add(dto);
                currentBadge = dto;
            }
            else if (nextThreshold is null)
            {
                nextThreshold = badge.PointsThreshold;
            }
        }

        return new ProgressOverviewDto(
            overallCompletion,
            completedLessons,
            inProgressLessons,
            totalLessons,
            unitDtos,
            totalPoints,
            streak?.CurrentStreak ?? 0,
            streak?.LongestStreak ?? 0,
            currentBadge,
            nextThreshold,
            earnedBadges);
    }
}

