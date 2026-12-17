using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/progress")]
[Authorize(Roles = "student")]
public class ProgressController : ControllerBase
{
    private readonly IWeakTopicService _weakTopics;
    private readonly IProgressOverviewService _overview;
    private readonly ICurrentUserService _currentUser;
    private readonly CodeBacDbContext _db;

    public ProgressController(
        IWeakTopicService weakTopics,
        IProgressOverviewService overview,
        ICurrentUserService currentUser,
        CodeBacDbContext db)
    {
        _weakTopics = weakTopics;
        _overview = overview;
        _currentUser = currentUser;
        _db = db;
    }

    private Guid StudentId => _currentUser.UserId == Guid.Empty
        ? throw new ForbiddenException("Invalid student identity.")
        : _currentUser.UserId;

    // GET /api/v1/recommendations?page=1&pageSize=20
    [HttpGet("/api/v1/recommendations")]
    public async Task<ActionResult<PagedResult<RecommendationDto>>> GetRecommendations(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);
        var studentId = StudentId;

        var recommendations = await _db.LearningRecommendations
            .AsNoTracking()
            .Where(r => r.StudentId == studentId
                        && !r.Lesson.IsDeleted
                        && !r.Lesson.Unit.IsDeleted
                        && !r.Lesson.Unit.Subject.IsDeleted)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Select(r => new RecommendationDto(
                r.Id,
                r.LessonId,
                r.Lesson.TitleAr,
                r.Lesson.TitleEn,
                r.Lesson.UnitId,
                r.Lesson.Unit.TitleAr,
                r.Lesson.Unit.TitleEn,
                r.Reason,
                r.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(recommendations);
    }

    // GET /api/v1/progress/weak-topics?page=1&pageSize=20
    [HttpGet("weak-topics")]
    public async Task<ActionResult<PagedResult<WeakTopicDto>>> GetWeakTopics(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);
        var topics = await _weakTopics.GetWeakTopicsAsync(StudentId, ct);
        return Ok(PagedResult.Paginate(topics, page, pageSize));
    }

    // GET /api/v1/progress/overview
    // Canonical progress overview: overall, per-unit, points, streak, and badges.
    [HttpGet("overview")]
    public async Task<ActionResult<ProgressOverviewDto>> GetOverview(CancellationToken ct = default) =>
        Ok(await _overview.GetOverviewAsync(StudentId, ct));

    // GET /api/v1/progress/summary
    // Overall curriculum completion plus streak/points in one small payload.
    [HttpGet("summary")]
    public async Task<ActionResult<ProgressSummaryDto>> GetSummary(CancellationToken ct)
    {
        var studentId = StudentId;

        var totalLessons = await _db.Lessons
            .AsNoTracking()
            .CountAsync(l => !l.IsDeleted && !l.Unit.IsDeleted && !l.Unit.Subject.IsDeleted, ct);

        var statusCounts = await _db.Progresses
            .AsNoTracking()
            .Where(p => p.StudentId == studentId
                        && !p.Lesson.IsDeleted
                        && !p.Lesson.Unit.IsDeleted
                        && !p.Lesson.Unit.Subject.IsDeleted)
            .GroupBy(p => p.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var completedLessons = statusCounts.FirstOrDefault(s => s.Status == ProgressStatus.Completed)?.Count ?? 0;
        var inProgressLessons = statusCounts.FirstOrDefault(s => s.Status == ProgressStatus.InProgress)?.Count ?? 0;

        var totalPoints = await _db.StudentProfiles
            .AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .Select(p => (int?)p.TotalPoints)
            .FirstOrDefaultAsync(ct) ?? 0;

        var streak = await _db.Streaks
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.StudentId == studentId, ct);

        var completion = totalLessons > 0
            ? Math.Round(completedLessons * 100.0m / totalLessons, 1)
            : 0m;

        return Ok(new ProgressSummaryDto(
            completion,
            completedLessons,
            inProgressLessons,
            totalLessons,
            totalPoints,
            streak?.CurrentStreak ?? 0,
            streak?.LongestStreak ?? 0));
    }
}
