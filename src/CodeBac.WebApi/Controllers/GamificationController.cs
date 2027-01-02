using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Gamification;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

/// <summary>One row of either leaderboard.</summary>
public record LeaderboardEntryDto(
    int Rank,
    Guid StudentId,
    string FullName,
    int Points,
    string? BadgeLevel);

/// <summary>Envelope for a leaderboard response.</summary>
public record LeaderboardDto(
    string Type,
    DateTime? WeekStartUtc,
    IReadOnlyList<LeaderboardEntryDto> Entries,
    int? CurrentUserRank = null);

[ApiController]
[Route("api/v1/gamification")]
[Authorize]
public class GamificationController : ControllerBase
{
    private const int TopCount = 50;

    private readonly CodeBacDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly ICurrentUserService _currentUser;

    public GamificationController(
        CodeBacDbContext db,
        TimeProvider timeProvider,
        ICurrentUserService currentUser)
    {
        _db = db;
        _timeProvider = timeProvider;
        _currentUser = currentUser;
    }

    private Guid StudentId => _currentUser.UserId == Guid.Empty
        ? throw new ForbiddenException("Invalid student identity.")
        : _currentUser.UserId;

    // GET /api/v1/gamification/leaderboard?type=alltime|weekly
    [HttpGet("leaderboard")]
    [EnableRateLimiting("read-heavy")]
    public async Task<ActionResult<LeaderboardDto>> GetLeaderboard(
        [FromQuery] string type = "alltime", CancellationToken ct = default)
    {
        if (string.Equals(type, "weekly", StringComparison.OrdinalIgnoreCase))
        {
            return Ok(await GetWeeklyLeaderboardAsync(ct));
        }

        if (!string.Equals(type, "alltime", StringComparison.OrdinalIgnoreCase))
        {
            throw new AppException(
                "Type must be 'alltime' or 'weekly'.",
                "INVALID_LEADERBOARD_TYPE",
                400);
        }

        var entries = await _db.StudentProfiles
            .AsNoTracking()
            .Where(p => p.LeaderboardOptIn && p.Student.IsActive)
            .OrderByDescending(p => p.TotalPoints)
            .ThenBy(p => p.CreatedAt)
            .ThenBy(p => p.StudentId)
            .Take(TopCount)
            .Select(p => new
            {
                p.StudentId,
                p.Student.FullName,
                p.TotalPoints,
                BadgeLevel = _db.StudentBadges
                    .Where(sb => sb.StudentId == p.StudentId)
                    .OrderByDescending(sb => sb.Badge.PointsThreshold)
                    .Select(sb => (string?)sb.Badge.Level.ToString())
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        var ranked = entries
            .Select((e, i) => new LeaderboardEntryDto(i + 1, e.StudentId, e.FullName, e.TotalPoints, e.BadgeLevel))
            .ToList();

        var callerRank = await ResolveAllTimeCallerRankAsync(ranked, ct);

        return Ok(new LeaderboardDto("alltime", null, ranked, callerRank));
    }

    // GET /api/v1/gamification/me
    // Student gamification dashboard: points, current badge, next threshold, streak, and own ranks.
    [HttpGet("me")]
    [Authorize(Roles = "student")]
    [EnableRateLimiting("read-heavy")]
    public async Task<ActionResult<GamificationMeDto>> GetMe(CancellationToken ct = default)
    {
        var studentId = StudentId;

        var profile = await _db.StudentProfiles
            .AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .Select(p => new { p.TotalPoints, p.LeaderboardOptIn })
            .FirstOrDefaultAsync(ct);

        var streak = await _db.Streaks
            .AsNoTracking()
            .Where(s => s.StudentId == studentId)
            .Select(s => new { s.CurrentStreak, s.LongestStreak })
            .FirstOrDefaultAsync(ct);

        var badges = await _db.Badges
            .AsNoTracking()
            .OrderBy(b => b.PointsThreshold)
            .ThenBy(b => b.Id)
            .ToListAsync(ct);

        var earnedAt = await _db.StudentBadges
            .AsNoTracking()
            .Where(sb => sb.StudentId == studentId)
            .ToDictionaryAsync(sb => sb.BadgeId, sb => sb.EarnedAt, ct);

        GamificationBadgeDto? currentBadge = null;
        int? nextThreshold = null;

        foreach (var b in badges)
        {
            if (earnedAt.TryGetValue(b.Id, out var earned))
            {
                currentBadge = new GamificationBadgeDto(
                    b.Id,
                    b.Title,
                    b.Description,
                    b.Level.ToString(),
                    b.PointsThreshold,
                    earned);
            }
            else if (nextThreshold is null)
            {
                nextThreshold = b.PointsThreshold;
            }
        }

        int? allTimeRank = null;
        int? weeklyRank = null;

        if (profile is not null && profile.LeaderboardOptIn)
        {
            allTimeRank = await ResolveAllTimeCallerRankAsync([], ct);
            weeklyRank = await ResolveWeeklyCallerRankAsync(GetCairoWeekStartUtc(), [], ct);
        }

        return Ok(new GamificationMeDto(
            TotalPoints: profile?.TotalPoints ?? 0,
            CurrentBadge: currentBadge,
            NextBadgeThreshold: nextThreshold,
            CurrentStreak: streak?.CurrentStreak ?? 0,
            LongestStreak: streak?.LongestStreak ?? 0,
            AllTimeRank: allTimeRank,
            WeeklyRank: weeklyRank,
            LeaderboardOptIn: profile?.LeaderboardOptIn ?? true));
    }

    // GET /api/v1/gamification/points-history?page=1&pageSize=20 (spec name)
    // GET /api/v1/gamification/points?page=1&pageSize=20 (alias)
    // Points ledger history for the current student, newest first.
    [HttpGet("points-history")]
    [HttpGet("points")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<PagedResult<PointTransactionDto>>> GetPoints(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);
        var studentId = StudentId;

        var points = await _db.PointsTransactions
            .AsNoTracking()
            .Where(t => t.StudentId == studentId)
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Select(t => new PointTransactionDto(t.Id, t.Points, t.Reason, t.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(points);
    }

    // GET /api/v1/gamification/badges
    // Every milestone badge, split into earned and locked, plus the next threshold.
    [HttpGet("badges")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<BadgeProgressDto>> GetBadges(CancellationToken ct)
    {
        var studentId = StudentId;

        var totalPoints = await _db.StudentProfiles
            .AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .Select(p => (int?)p.TotalPoints)
            .FirstOrDefaultAsync(ct) ?? 0;

        var badges = await _db.Badges
            .AsNoTracking()
            .OrderBy(b => b.PointsThreshold)
            .ThenBy(b => b.Id)
            .ToListAsync(ct);

        var earnedAt = await _db.StudentBadges
            .AsNoTracking()
            .Where(sb => sb.StudentId == studentId)
            .ToDictionaryAsync(sb => sb.BadgeId, sb => sb.EarnedAt, ct);

        var all = badges
            .Select(b => new GamificationBadgeDto(
                b.Id,
                b.Title,
                b.Description,
                b.Level.ToString(),
                b.PointsThreshold,
                earnedAt.TryGetValue(b.Id, out var earned) ? earned : null))
            .ToList();

        var earnedBadges = all.Where(b => b.EarnedAt is not null).ToList();
        var lockedBadges = all.Where(b => b.EarnedAt is null).ToList();

        return Ok(new BadgeProgressDto(
            earnedBadges,
            lockedBadges,
            totalPoints,
            lockedBadges.Count > 0 ? lockedBadges[0].PointsThreshold : (int?)null));
    }

    private async Task<LeaderboardDto> GetWeeklyLeaderboardAsync(CancellationToken ct)
    {
        var weekStartUtc = GetCairoWeekStartUtc();

        // Weekly points: sum of ledger transactions since the Cairo Saturday reset.
        var entries = await _db.PointsTransactions
            .AsNoTracking()
            .Where(t => t.CreatedAt >= weekStartUtc)
            .GroupBy(t => t.StudentId)
            .Select(g => new { StudentId = g.Key, WeeklyPoints = g.Sum(t => t.Points) })
            .Join(_db.StudentProfiles.Where(p => p.LeaderboardOptIn && p.Student.IsActive),
                x => x.StudentId,
                p => p.StudentId,
                (x, p) => new
                {
                    x.StudentId,
                    x.WeeklyPoints,
                    p.Student.FullName,
                    BadgeLevel = _db.StudentBadges
                        .Where(sb => sb.StudentId == p.StudentId)
                        .OrderByDescending(sb => sb.Badge.PointsThreshold)
                        .Select(sb => (string?)sb.Badge.Level.ToString())
                        .FirstOrDefault()
                })
            .OrderByDescending(x => x.WeeklyPoints)
            .ThenBy(x => x.StudentId)
            .Take(TopCount)
            .ToListAsync(ct);

        var ranked = entries
            .Select((e, i) => new LeaderboardEntryDto(i + 1, e.StudentId, e.FullName, e.WeeklyPoints, e.BadgeLevel))
            .ToList();

        var callerRank = await ResolveWeeklyCallerRankAsync(weekStartUtc, ranked, ct);

        return new LeaderboardDto("weekly", weekStartUtc, ranked, callerRank);
    }

    private async Task<int?> ResolveAllTimeCallerRankAsync(
        IReadOnlyList<LeaderboardEntryDto> topEntries,
        CancellationToken ct)
    {
        var callerId = _currentUser.UserId;
        if (callerId == Guid.Empty)
        {
            return null;
        }

        var inTop = topEntries.FirstOrDefault(e => e.StudentId == callerId);
        if (inTop is not null)
        {
            return inTop.Rank;
        }

        var me = await _db.StudentProfiles
            .AsNoTracking()
            .Where(p => p.StudentId == callerId && p.LeaderboardOptIn && p.Student.IsActive)
            .Select(p => new { p.TotalPoints, p.CreatedAt, p.StudentId })
            .FirstOrDefaultAsync(ct);

        if (me is null)
        {
            return null;
        }

        var ahead = await _db.StudentProfiles
            .AsNoTracking()
            .CountAsync(p =>
                p.LeaderboardOptIn &&
                p.Student.IsActive &&
                (p.TotalPoints > me.TotalPoints ||
                 (p.TotalPoints == me.TotalPoints &&
                  (p.CreatedAt < me.CreatedAt ||
                   (p.CreatedAt == me.CreatedAt && p.StudentId.CompareTo(me.StudentId) < 0)))),
                ct);

        return ahead + 1;
    }

    private async Task<int?> ResolveWeeklyCallerRankAsync(
        DateTime weekStartUtc,
        IReadOnlyList<LeaderboardEntryDto> topEntries,
        CancellationToken ct)
    {
        var callerId = _currentUser.UserId;
        if (callerId == Guid.Empty)
        {
            return null;
        }

        var inTop = topEntries.FirstOrDefault(e => e.StudentId == callerId);
        if (inTop is not null)
        {
            return inTop.Rank;
        }

        var isEligible = await _db.StudentProfiles
            .AsNoTracking()
            .AnyAsync(p => p.StudentId == callerId && p.LeaderboardOptIn && p.Student.IsActive, ct);

        if (!isEligible)
        {
            return null;
        }

        var myWeekly = await _db.PointsTransactions
            .AsNoTracking()
            .Where(t => t.StudentId == callerId && t.CreatedAt >= weekStartUtc)
            .GroupBy(t => t.StudentId)
            .Select(g => new { WeeklyPoints = g.Sum(t => t.Points) })
            .FirstOrDefaultAsync(ct);

        if (myWeekly is null)
        {
            return null;
        }

        var ahead = await _db.PointsTransactions
            .AsNoTracking()
            .Where(t => t.CreatedAt >= weekStartUtc)
            .GroupBy(t => t.StudentId)
            .Select(g => new { StudentId = g.Key, WeeklyPoints = g.Sum(t => t.Points) })
            .Join(_db.StudentProfiles.Where(p => p.LeaderboardOptIn && p.Student.IsActive),
                x => x.StudentId,
                p => p.StudentId,
                (x, _) => x)
            .CountAsync(x =>
                x.WeeklyPoints > myWeekly.WeeklyPoints ||
                (x.WeeklyPoints == myWeekly.WeeklyPoints && x.StudentId.CompareTo(callerId) < 0),
                ct);

        return ahead + 1;
    }

    /// <summary>
    /// Most recent Saturday 00:00 Cairo time, converted to UTC. The weekly leaderboard
    /// resets at that boundary (Egypt observes DST, hence the zone conversion).
    /// </summary>
    private DateTime GetCairoWeekStartUtc()
    {
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
        var cairoNow = TimeZoneInfo.ConvertTimeFromUtc(_timeProvider.GetUtcNow().UtcDateTime, cairo);
        var daysSinceSaturday = ((int)cairoNow.DayOfWeek + 1) % 7;
        var cairoWeekStart = cairoNow.Date.AddDays(-daysSinceSaturday);
        return TimeZoneInfo.ConvertTimeToUtc(cairoWeekStart, cairo);
    }
}
