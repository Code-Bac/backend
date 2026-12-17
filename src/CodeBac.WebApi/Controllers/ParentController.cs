using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

/// <summary>Read-only progress summary of one linked student.</summary>
public record ParentStudentProgressDto(
    Guid StudentId,
    string FullName,
    int TotalPoints,
    int CurrentStreak,
    int LongestStreak,
    decimal CurriculumCompletionPercentage,
    int CompletedLessons,
    int TotalLessons,
    decimal? LatestQuizScore,
    decimal? BestQuizScore,
    IReadOnlyList<WeakTopicDto> WeakTopics);

[ApiController]
[Route("api/v1/parent")]
[Authorize(Roles = "parent")]
public class ParentController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly IWeakTopicService _weakTopics;
    private readonly IProgressOverviewService _overview;
    private readonly IParentLinkingService _parentLinking;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _timeProvider;

    public ParentController(
        CodeBacDbContext db,
        IWeakTopicService weakTopics,
        IProgressOverviewService overview,
        IParentLinkingService parentLinking,
        ICurrentUserService currentUser,
        TimeProvider timeProvider)
    {
        _db = db;
        _weakTopics = weakTopics;
        _overview = overview;
        _parentLinking = parentLinking;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    // POST /api/v1/parent/link
    [ServiceFilter(typeof(ParentLinkingRateLimitFilter))]
    [HttpPost("link")]
    public async Task<ActionResult<ParentStudentDto>> LinkStudent(
        [FromBody] LinkStudentRequest request,
        CancellationToken ct)
    {
        var parentId = _currentUser.UserId;
        if (parentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid parent identity.");
        }

        var linkedStudent = await _parentLinking.LinkExistingParentAsync(
            parentId,
            request.LinkingCode,
            _timeProvider.GetUtcNow().UtcDateTime,
            ct);

        return Ok(linkedStudent);
    }

    // GET /api/v1/parent/students
    [HttpGet("students")]
    public async Task<ActionResult<List<ParentStudentDto>>> GetStudents(CancellationToken ct)
    {
        var parentId = _currentUser.UserId;
        if (parentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid parent identity.");
        }

        var students = await _db.ParentStudentRelationships
            .AsNoTracking()
            .Where(r => r.ParentId == parentId)
            .OrderBy(r => r.CreatedAt)
            .Select(r => new ParentStudentDto(
                r.StudentId,
                r.Student.FullName,
                r.Student.StudentProfile != null ? r.Student.StudentProfile.TotalPoints : 0,
                0, // streaks filled in below (no User→Streak navigation in the model)
                r.CreatedAt))
            .ToListAsync(ct);

        // Streaks have no navigation from User in the model; read them in one query.
        var streaks = await _db.Streaks
            .AsNoTracking()
            .Where(s => students.Select(x => x.StudentId).Contains(s.StudentId))
            .ToDictionaryAsync(s => s.StudentId, s => s.CurrentStreak, ct);

        return Ok(students.Select(s => s with { CurrentStreak = streaks.GetValueOrDefault(s.StudentId) }).ToList());
    }

    // GET /api/v1/parent/students/{id}/dashboard
    // Read-only alias of GET /api/v1/progress/overview for a linked student.
    [HttpGet("students/{id:guid}/dashboard")]
    public async Task<ActionResult<ProgressOverviewDto>> GetStudentDashboard(
        Guid id,
        CancellationToken ct = default)
    {
        var parentId = _currentUser.UserId;
        if (parentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid parent identity.");
        }

        var linked = await _db.ParentStudentRelationships
            .AsNoTracking()
            .AnyAsync(r => r.ParentId == parentId && r.StudentId == id, ct);

        if (!linked)
        {
            throw new NotFoundException("Student", id);
        }

        return Ok(await _overview.GetOverviewAsync(id, ct));
    }

    // GET /api/v1/parent/students/{studentId}/progress
    // Unlinked students are reported as 404 so parent IDs cannot be probed.
    [HttpGet("students/{studentId:guid}/progress")]
    public async Task<ActionResult<ParentStudentProgressDto>> GetStudentProgress(Guid studentId, CancellationToken ct)
    {
        var parentId = _currentUser.UserId;
        if (parentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid parent identity.");
        }

        var linked = await _db.ParentStudentRelationships
            .AsNoTracking()
            .AnyAsync(r => r.ParentId == parentId && r.StudentId == studentId, ct);

        if (!linked)
        {
            throw new NotFoundException("Student", studentId);
        }

        var student = await _db.Users
            .AsNoTracking()
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == studentId, ct);

        if (student == null)
        {
            throw new NotFoundException("Student", studentId);
        }

        var streak = await _db.Streaks
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.StudentId == studentId, ct);

        var totalLessons = await _db.Lessons
            .AsNoTracking()
            .CountAsync(l => !l.IsDeleted && !l.Unit.IsDeleted && !l.Unit.Subject.IsDeleted, ct);

        var completedLessons = await _db.Progresses
            .AsNoTracking()
            .CountAsync(p => p.StudentId == studentId
                             && p.Status == ProgressStatus.Completed
                             && !p.Lesson.IsDeleted
                             && !p.Lesson.Unit.IsDeleted
                             && !p.Lesson.Unit.Subject.IsDeleted, ct);

        // Quiz performance across all submitted attempts (this week is not distinguished —
        // the SRS asks for overall quiz scores).
        var quizScores = await _db.QuizAttempts
            .AsNoTracking()
            .WhereActive()
            .Where(a => a.StudentId == studentId && a.SubmittedAt != null && a.MaxScore > 0)
            .Select(a => a.Score * 100m / a.MaxScore)
            .ToListAsync(ct);

        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);

        return Ok(new ParentStudentProgressDto(
            studentId,
            student.FullName,
            student.StudentProfile?.TotalPoints ?? 0,
            streak?.CurrentStreak ?? 0,
            streak?.LongestStreak ?? 0,
            totalLessons > 0 ? Math.Round(completedLessons * 100.0m / totalLessons, 1) : 0m,
            completedLessons,
            totalLessons,
            quizScores.Count > 0 ? decimal.Round(quizScores.OrderBy(s => s).Last(), 1) : null,
            quizScores.Count > 0 ? decimal.Round(quizScores.Max(), 1) : null,
            weakTopics));
    }
}
