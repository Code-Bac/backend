using System.Data;
using CodeBac.Application.Common;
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

    public GamificationController(CodeBacDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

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
            .Where(p => p.LeaderboardOptIn)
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

    private async Task<LeaderboardDto> GetWeeklyLeaderboardAsync(CancellationToken ct)
    {
        var weekStartUtc = GetCairoWeekStartUtc();

        // Weekly points: sum of ledger transactions since the Cairo Saturday reset.
        var entries = await _db.PointsTransactions
            .AsNoTracking()
            .Where(t => t.CreatedAt >= weekStartUtc)
            .GroupBy(t => t.StudentId)
            .Select(g => new { StudentId = g.Key, WeeklyPoints = g.Sum(t => t.Points) })
            .Join(_db.StudentProfiles.Where(p => p.LeaderboardOptIn),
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
