using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/users")]
[Authorize(Roles = "student")]
public class UsersController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly IWeakTopicService _weakTopics;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _timeProvider;

    public UsersController(
        CodeBacDbContext db,
        IWeakTopicService weakTopics,
        ICurrentUserService currentUser,
        TimeProvider timeProvider)
    {
        _db = db;
        _weakTopics = weakTopics;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    private Guid StudentId => _currentUser.UserId == Guid.Empty
        ? throw new ForbiddenException("Invalid student identity.")
        : _currentUser.UserId;

    // GET /api/v1/users/me
    [HttpGet("me")]
    public async Task<ActionResult<UserProfileDto>> GetMe(CancellationToken ct)
    {
        var studentId = StudentId;

        var user = await _db.Users
            .AsNoTracking()
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == studentId, ct);

        if (user == null)
        {
            throw new NotFoundException("User", studentId);
        }

        return Ok(new UserProfileDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Role.ToString().ToLowerInvariant(),
            user.Gender,
            user.EmailVerified,
            user.StudentProfile?.TotalPoints ?? 0,
            user.StudentProfile?.LeaderboardOptIn ?? false,
            user.CreatedAt));
    }

    // GET /api/v1/users/me/dashboard
    // Single unified analytics payload (Task BE-14): points, badge, streak, curriculum
    // progress and weak topics, aggregated in a handful of parallelizable queries.
    [HttpGet("me/dashboard")]
    public async Task<ActionResult<StudentDashboardDto>> GetDashboard(CancellationToken ct)
    {
        var studentId = StudentId;

        var profile = await _db.StudentProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId, ct);

        var streak = await _db.Streaks
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.StudentId == studentId, ct);

        var topBadge = await _db.StudentBadges
            .AsNoTracking()
            .Include(sb => sb.Badge)
            .Where(sb => sb.StudentId == studentId)
            .OrderByDescending(sb => sb.Badge.Level)
            .FirstOrDefaultAsync(ct);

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

        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);

        var badgeDto = topBadge == null
            ? null
            : new BadgeDto(
                topBadge.BadgeId,
                topBadge.Badge.Title,
                topBadge.Badge.Level.ToString(),
                topBadge.EarnedAt);

        var completion = totalLessons > 0
            ? Math.Round(completedLessons * 100.0m / totalLessons, 1)
            : 0m;

        return Ok(new StudentDashboardDto(
            profile?.TotalPoints ?? 0,
            streak?.CurrentStreak ?? 0,
            streak?.LongestStreak ?? 0,
            badgeDto,
            completion,
            completedLessons,
            totalLessons,
            weakTopics));
    }

    // PUT /api/v1/users/profile
    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken ct)
    {
        var studentId = StudentId;

        var user = await _db.Users
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == studentId, ct);

        if (user == null)
        {
            throw new NotFoundException("User", studentId);
        }

        if (!string.IsNullOrWhiteSpace(request.FullName))
        {
            user.FullName = request.FullName.Trim();
        }

        if (request.Gender.HasValue)
        {
            user.Gender = request.Gender.Value;
        }

        if (request.LeaderboardOptIn.HasValue && user.StudentProfile != null)
        {
            user.StudentProfile.LeaderboardOptIn = request.LeaderboardOptIn.Value;
        }

        await _db.SaveChangesAsync(ct);

        return NoContent();
    }

    // GET /api/v1/users/me/linking-code
    // Returns the student's active (unused) parent linking code; generates a new one if
    // the previous code was already consumed by a parent registration.
    [HttpGet("me/linking-code")]
    public async Task<ActionResult<LinkingCodeDto>> GetLinkingCode(CancellationToken ct)
    {
        var studentId = StudentId;

        var code = await _db.ParentLinkingCodes
            .Where(c => c.StudentId == studentId && !c.IsUsed)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (code == null)
        {
            code = new ParentLinkingCode
            {
                StudentId = studentId,
                Code = GenerateLinkingCode()
            };
            _db.ParentLinkingCodes.Add(code);
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new LinkingCodeDto(code.Code, code.CreatedAt, code.IsUsed));
    }

    // Mirrors AuthController.GenerateLinkingCode: 8 alphanumeric chars from 48 bits of CSPRNG.
    private static string GenerateLinkingCode()
    {
        var bytes = new byte[6];
        using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes)[..8].ToUpperInvariant().Replace("+", "A").Replace("/", "B");
    }
}
