using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Gamification;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
    IReadOnlyList<LeaderboardEntryDto> Entries);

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

        return Ok(new LeaderboardDto(
            "alltime",
            null,
            entries.Select((e, i) => new LeaderboardEntryDto(i + 1, e.StudentId, e.FullName, e.TotalPoints, e.BadgeLevel))
                .ToList()));
    }

    // GET /api/v1/gamification/points?page=1&pageSize=20
    // Points ledger history for the current student, newest first.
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

        return new LeaderboardDto(
            "weekly",
            weekStartUtc,
            entries.Select((e, i) => new LeaderboardEntryDto(i + 1, e.StudentId, e.FullName, e.WeeklyPoints, e.BadgeLevel))
                .ToList());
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
