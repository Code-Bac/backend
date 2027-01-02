using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/users")]
[Authorize]
public class UsersController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly IWeakTopicService _weakTopics;
    private readonly IParentLinkingService _parentLinking;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserSessionValidator _sessionValidator;
    private readonly TimeProvider _timeProvider;
    private readonly UserManager<AppUser> _userManager;

    public UsersController(
        CodeBacDbContext db,
        IWeakTopicService weakTopics,
        IParentLinkingService parentLinking,
        ICurrentUserService currentUser,
        IUserSessionValidator sessionValidator,
        TimeProvider timeProvider,
        UserManager<AppUser> userManager)
    {
        _db = db;
        _weakTopics = weakTopics;
        _parentLinking = parentLinking;
        _currentUser = currentUser;
        _sessionValidator = sessionValidator;
        _timeProvider = timeProvider;
        _userManager = userManager;
    }

    private Guid CurrentUserId => _currentUser.UserId == Guid.Empty
        ? throw new ForbiddenException("Invalid user identity.")
        : _currentUser.UserId;

    // GET /api/v1/users/me
    [HttpGet("me")]
    public async Task<ActionResult<UserProfileDto>> GetMe(CancellationToken ct)
    {
        var userId = CurrentUserId;

        var user = await _db.Users
            .AsNoTracking()
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            throw new NotFoundException("User", userId);
        }

        if (!user.IsActive)
        {
            throw new ForbiddenException("Account is suspended.", ErrorCodes.AccountSuspended);
        }

        var isStudent = user.Role == UserRole.Student;

        return Ok(new UserProfileDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Role.ToString().ToLowerInvariant(),
            user.Gender,
            user.EmailVerified,
            isStudent ? user.StudentProfile?.TotalPoints ?? 0 : null,
            isStudent ? user.StudentProfile?.LeaderboardOptIn ?? true : null,
            user.CreatedAt));
    }

    // GET /api/v1/users/me/dashboard
    // Single unified analytics payload (Task BE-14): points, badge, streak, curriculum
    // progress and weak topics, aggregated in a handful of parallelizable queries.
    [HttpGet("me/dashboard")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<StudentDashboardDto>> GetDashboard(CancellationToken ct)
    {
        var studentId = CurrentUserId;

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
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken ct)
    {
        var userId = CurrentUserId;

        string? trimmedName = null;
        if (request.FullName is not null)
        {
            trimmedName = request.FullName.Trim();
            if (string.IsNullOrEmpty(trimmedName) || trimmedName.Length > 100)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["fullName"] = ["Full name must be between 1 and 100 characters."] });
            }
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.AcquireAdvisoryLockAsync($"user:{userId}", ct);

        var user = await _db.Users
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            throw new NotFoundException("User", userId);
        }

        if (!user.IsActive)
        {
            throw new ForbiddenException("Account is suspended.", ErrorCodes.AccountSuspended);
        }

        if (request.LeaderboardOptIn.HasValue && user.Role != UserRole.Student)
        {
            throw new ForbiddenException("Only students can update leaderboard preferences.");
        }

        if (trimmedName is not null)
        {
            user.FullName = trimmedName;
            var appUser = await _userManager.FindByIdAsync(userId.ToString());
            if (appUser != null)
            {
                appUser.FullName = trimmedName;
                var updateResult = await _userManager.UpdateAsync(appUser);
                if (!updateResult.Succeeded)
                {
                    var errors = string.Join("; ", updateResult.Errors.Select(e => e.Description));
                    throw new InvalidOperationException($"Failed to update identity user profile: {errors}");
                }
            }
        }

        if (request.Gender.HasValue)
        {
            user.Gender = request.Gender.Value;
        }

        if (request.LeaderboardOptIn.HasValue && user.Role == UserRole.Student)
        {
            if (user.StudentProfile == null)
            {
                user.StudentProfile = new StudentProfile
                {
                    StudentId = user.Id,
                    LeaderboardOptIn = request.LeaderboardOptIn.Value
                };
                _db.StudentProfiles.Add(user.StudentProfile);
            }
            else
            {
                user.StudentProfile.LeaderboardOptIn = request.LeaderboardOptIn.Value;
            }
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return NoContent();
    }

    // GET /api/v1/users/me/linking-code
    // Returns the student's active (unused, unrevoked) parent linking code; generates a new one
    // with no expiry when none exists.
    [HttpGet("me/linking-code")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<LinkingCodeDto>> GetLinkingCode(CancellationToken ct)
    {
        var code = await _parentLinking.GetOrCreateActiveCodeAsync(
            CurrentUserId,
            _timeProvider.GetUtcNow().UtcDateTime,
            ct);

        return Ok(code);
    }

    // POST /api/v1/users/me/linking-code/regenerate
    [HttpPost("me/linking-code/regenerate")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<LinkingCodeDto>> RegenerateLinkingCode(CancellationToken ct)
    {
        var code = await _parentLinking.RegenerateCodeAsync(
            CurrentUserId,
            _timeProvider.GetUtcNow().UtcDateTime,
            ct);

        return Ok(code);
    }

    // DELETE /api/v1/users/me
    // Anonymizes the caller's account: nulls PII on USERS + Identity, revokes all refresh tokens,
    // deletes parent links and community posts/answers, keeps academic records (submissions,
    // attempts, progress, points, badges, streaks) attributed to the anonymous GUID.
    // Idempotent: a repeat call on an already-anonymized account returns 204.
    [HttpDelete("me")]
    [Authorize(Roles = "student")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteMe(CancellationToken ct)
    {
        var studentId = CurrentUserId;

        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.AcquireAdvisoryLockAsync($"user:{studentId}", ct);

            var user = await _db.Users.FindAsync(new object[] { studentId }, ct);
            if (user == null)
                throw new NotFoundException("User", studentId);

            // ── Idempotency guard ─────────────────────────────────────────────────
            // A previously anonymized account has IsActive = false and email ending in
            // "@codebac.invalid". Repeated calls are safe no-ops.
            if (!user.IsActive && user.Email.EndsWith("@codebac.invalid", StringComparison.Ordinal))
            {
                await tx.RollbackAsync(ct);
                Response.Cookies.Delete(
                    RefreshCookieOptions.CookieName,
                    RefreshCookieOptions.Build());
                return NoContent();
            }

            // ── 1. Anonymize domain USERS row ─────────────────────────────────────
            user.FullName = "Deleted Student";
            user.Email = $"deleted+{studentId:N}@codebac.invalid";
            user.Gender = null;
            user.EmailVerified = false;
            user.IsActive = false;

            // ── 2. Anonymize ASP.NET Identity row ────────────────────────────────
            var appUser = await _userManager.FindByIdAsync(studentId.ToString());
            if (appUser != null)
            {
                appUser.Email = user.Email;
                appUser.NormalizedEmail = user.Email.ToUpperInvariant();
                appUser.UserName = user.Email;
                appUser.NormalizedUserName = user.Email.ToUpperInvariant();
                appUser.FullName = "Deleted Student";
                appUser.EmailConfirmed = false;
                appUser.PasswordHash = null;           // unverifiable — login path will fail password check
                appUser.SecurityStamp = Guid.NewGuid().ToString(); // invalidates any outstanding tokens
                var updateResult = await _userManager.UpdateAsync(appUser);
                if (!updateResult.Succeeded)
                {
                    var errors = string.Join("; ", updateResult.Errors.Select(e => e.Description));
                    throw new InvalidOperationException($"Failed to anonymize identity user: {errors}");
                }
            }

            // ── 3. Revoke all refresh tokens (keep rows for audit trail) ──────────
            await _db.RefreshTokens
                .Where(t => t.UserId == studentId && !t.IsRevoked)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true), ct);

            // ── 4. Delete parent linking codes + parent–student relationships ─────
            await _db.ParentLinkingCodes
                .Where(c => c.StudentId == studentId)
                .ExecuteDeleteAsync(ct);

            await _db.ParentStudentRelationships
                .Where(r => r.StudentId == studentId || r.ParentId == studentId)
                .ExecuteDeleteAsync(ct);

            // ── 5. Delete community answers first (FK to posts), then posts ───────
            // Load post IDs first so we can delete answers that reference them.
            var postIds = await _db.CommunityPosts
                .Where(p => p.UserId == studentId)
                .Select(p => p.Id)
                .ToListAsync(ct);

            if (postIds.Count > 0)
            {
                await _db.CommunityAnswers
                    .Where(a => postIds.Contains(a.PostId))
                    .ExecuteDeleteAsync(ct);
            }

            // Also delete any answers the student wrote on other people's posts.
            await _db.CommunityAnswers
                .Where(a => a.UserId == studentId)
                .ExecuteDeleteAsync(ct);

            await _db.CommunityPosts
                .Where(p => p.UserId == studentId)
                .ExecuteDeleteAsync(ct);

            // ── 6. Persist USERS row changes and commit atomically ────────────────
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        _sessionValidator.InvalidateUser(studentId);

        // ── 7. Clear the refresh-token cookie ─────────────────────────────────────
        Response.Cookies.Delete(
            RefreshCookieOptions.CookieName,
            RefreshCookieOptions.Build());

        return NoContent();
    }
}
