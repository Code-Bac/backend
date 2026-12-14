using System.Security.Cryptography;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController : ControllerBase
{
    private readonly UserManager<AppUser> _userManager;
    private readonly SignInManager<AppUser> _signInManager;
    private readonly TokenService _tokenService;
    private readonly CodeBacDbContext _db;
    private readonly IEmailSender _emailSender;
    private readonly ILogger<AuthController> _logger;
    private readonly TimeProvider _timeProvider;

    public AuthController(
        UserManager<AppUser> userManager,
        SignInManager<AppUser> signInManager,
        TokenService tokenService,
        CodeBacDbContext db,
        IEmailSender emailSender,
        ILogger<AuthController> logger,
        TimeProvider? timeProvider = null)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _tokenService = tokenService;
        _db = db;
        _emailSender = emailSender;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // POST /api/v1/auth/register/student
    [HttpPost("register/student")]
    public async Task<IActionResult> RegisterStudent([FromBody] StudentRegisterDto dto, CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var appUser = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = dto.Email,
                Email = dto.Email,
                FullName = dto.FullName
            };

            var result = await _userManager.CreateAsync(appUser, dto.Password);
            if (!result.Succeeded)
                ThrowIdentityError(result);

            await _userManager.AddToRoleAsync(appUser, "Student");

            var domainUser = new User
            {
                Id = appUser.Id,
                FullName = dto.FullName,
                Email = dto.Email,
                Role = Domain.Enums.UserRole.Student,
                Gender = dto.Gender,
                EmailVerified = false,
                IsActive = true
            };

            _db.Users.Add(domainUser);

            var profile = new StudentProfile { StudentId = appUser.Id };
            _db.StudentProfiles.Add(profile);

            var linkingCode = new ParentLinkingCode
            {
                StudentId = appUser.Id,
                Code = GenerateLinkingCode()
            };
            _db.ParentLinkingCodes.Add(linkingCode);

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            var token = await _userManager.GenerateEmailConfirmationTokenAsync(appUser);
            var scheme = Request?.Scheme ?? "https";
            var confirmationLink = Url?.Action(nameof(ConfirmEmail), "Auth", new { userId = appUser.Id, token }, scheme)
                ?? $"/api/v1/auth/confirm-email?userId={appUser.Id}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendEmailConfirmationAsync(appUser.Email!, appUser.FullName, confirmationLink, ct);

            return StatusCode(201);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // POST /api/v1/auth/register/parent
    [HttpPost("register/parent")]
    public async Task<IActionResult> RegisterParent([FromBody] ParentRegisterDto dto, CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            // Atomic claim: the conditional UPDATE ... WHERE NOT is_used guarantees exactly
            // one concurrent registration can consume a code (a naive SELECT-then-set would
            // let both pass and turn the loser into an ugly 500 from the unique constraint).
            var claimed = await _db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE ""PARENT_LINKING_CODES""
                SET is_used = true, used_at = {DateTime.UtcNow}
                WHERE code = {dto.LinkingCode} AND is_used = false;", ct);

            if (claimed == 0)
                throw new AppException(
                    "Invalid or already-used linking code.",
                    ErrorCodes.InvalidLinkingCode,
                    StatusCodes.Status400BadRequest);

            var linkingRecord = await _db.ParentLinkingCodes
                .SingleAsync(x => x.Code == dto.LinkingCode, ct);

            var appUser = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = dto.Email,
                Email = dto.Email,
                FullName = dto.FullName
            };

            var result = await _userManager.CreateAsync(appUser, dto.Password);
            if (!result.Succeeded)
                ThrowIdentityError(result);

            await _userManager.AddToRoleAsync(appUser, "Parent");

            var domainUser = new User
            {
                Id = appUser.Id,
                FullName = dto.FullName,
                Email = dto.Email,
                Role = Domain.Enums.UserRole.Parent,
                EmailVerified = false,
                IsActive = true
            };
            _db.Users.Add(domainUser);

            var relationship = new ParentStudentRelationship
            {
                ParentId = appUser.Id,
                StudentId = linkingRecord.StudentId
            };
            _db.ParentStudentRelationships.Add(relationship);

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            var token = await _userManager.GenerateEmailConfirmationTokenAsync(appUser);
            var scheme = Request?.Scheme ?? "https";
            var confirmationLink = Url?.Action(nameof(ConfirmEmail), "Auth", new { userId = appUser.Id, token }, scheme)
                ?? $"/api/v1/auth/confirm-email?userId={appUser.Id}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendEmailConfirmationAsync(appUser.Email!, appUser.FullName, confirmationLink, ct);

            return StatusCode(201);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // POST /api/v1/auth/resend-confirmation
    [EnableRateLimiting("auth-resend")] // anti email-bombing (closes the Task 2.6 TODO)
    [HttpPost("resend-confirmation")]
    public async Task<IActionResult> ResendConfirmation([FromBody] ResendConfirmationDto dto, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(dto.Email))
        {
            var appUser = await _userManager.FindByEmailAsync(dto.Email);
            if (appUser != null && !await _userManager.IsEmailConfirmedAsync(appUser))
            {
                var token = await _userManager.GenerateEmailConfirmationTokenAsync(appUser);
                var scheme = Request?.Scheme ?? "https";
                var confirmationLink = Url?.Action(nameof(ConfirmEmail), "Auth", new { userId = appUser.Id, token }, scheme)
                    ?? $"/api/v1/auth/confirm-email?userId={appUser.Id}&token={Uri.EscapeDataString(token)}";
                await _emailSender.SendEmailConfirmationAsync(appUser.Email!, appUser.FullName, confirmationLink, ct);
            }
        }

        return NoContent();
    }

    // POST /api/v1/auth/login
    [EnableRateLimiting("auth-ip")]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null)
            throw new AppException("Invalid credentials.", ErrorCodes.InvalidCredentials, StatusCodes.Status401Unauthorized);

        var domainUser = await _db.Users.FindAsync(new object[] { appUser.Id }, ct);
        if (domainUser is { IsActive: false })
            throw new AppException("Account is suspended.", ErrorCodes.AccountSuspended, StatusCodes.Status401Unauthorized);

        var result = await _signInManager.CheckPasswordSignInAsync(appUser, dto.Password, lockoutOnFailure: true);
        if (!result.Succeeded)
            throw new AppException("Invalid credentials.", ErrorCodes.InvalidCredentials, StatusCodes.Status401Unauthorized);

        // CheckPasswordSignInAsync skips Identity's PreSignInCheck, so RequireConfirmedEmail
        // is not enforced by it — enforce it explicitly (after the password check, so account
        // state is never revealed without valid credentials). Identity's EmailConfirmed flag
        // is the authoritative source: every confirmation path goes through UserManager.
        if (!appUser.EmailConfirmed)
            throw new AppException("Invalid credentials.", ErrorCodes.InvalidCredentials, StatusCodes.Status401Unauthorized);

        // Update streak (students only) under an advisory lock: two concurrent logins must
        // not double-increment the streak. The refresh-token row is written in the same
        // transaction so both side effects of a login commit atomically.
        var roles = await _userManager.GetRolesAsync(appUser);

        var accessToken = _tokenService.GenerateAccessToken(appUser, roles);
        var rawRefreshToken = _tokenService.GenerateRefreshToken();
        var tokenHash = _tokenService.HashToken(rawRefreshToken);

        await using (var streakTx = await _db.Database.BeginTransactionAsync(ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('streak:' || {appUser.Id}));", ct);

            if (roles.Contains("Student"))
            {
                var streak = await _db.Streaks.FirstOrDefaultAsync(s => s.StudentId == appUser.Id, ct);
                var today = GetCairoToday();

                if (streak == null)
                {
                    streak = new Streak { StudentId = appUser.Id, CurrentStreak = 1, LongestStreak = 1, LastLoginDate = today };
                    _db.Streaks.Add(streak);
                }
                else if (streak.LastLoginDate == today)
                {
                    // same day, no-op
                }
                else if (streak.LastLoginDate == today.AddDays(-1))
                {
                    streak.CurrentStreak++;
                    if (streak.CurrentStreak > streak.LongestStreak) streak.LongestStreak = streak.CurrentStreak;
                    streak.LastLoginDate = today;
                    streak.UpdatedAt = DateTime.UtcNow;
                }
                else
                {
                    streak.CurrentStreak = 1;
                    streak.LastLoginDate = today;
                    streak.UpdatedAt = DateTime.UtcNow;
                }
            }

            _db.RefreshTokens.Add(new RefreshToken
            {
                UserId = appUser.Id,
                TokenHash = tokenHash,
                ExpiresAt = DateTime.UtcNow.AddDays(7)
            });

            await _db.SaveChangesAsync(ct);
            await streakTx.CommitAsync(ct);
        }

        Response.Cookies.Append("refresh_token", rawRefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.None,
            Expires = DateTimeOffset.UtcNow.AddDays(7)
        });

        return Ok(new AuthResponseDto(appUser.Id, appUser.Email!, appUser.FullName, roles.FirstOrDefault() ?? "", accessToken));
    }

    // POST /api/v1/auth/refresh
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        if (!Request.Cookies.TryGetValue("refresh_token", out var rawToken))
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        var hash = _tokenService.HashToken(rawToken);
        var stored = await _db.RefreshTokens
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.TokenHash == hash && !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow, ct);

        if (stored == null)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        stored.IsRevoked = true;

        var appUser = await _userManager.FindByIdAsync(stored.UserId.ToString());
        if (appUser == null)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        // Suspended accounts must not be able to keep rotating refresh tokens.
        var refreshDomainUser = await _db.Users.FindAsync(new object[] { stored.UserId }, ct);
        if (refreshDomainUser is { IsActive: false })
            throw new AppException("Account is suspended.", ErrorCodes.AccountSuspended, StatusCodes.Status401Unauthorized);

        var roles = await _userManager.GetRolesAsync(appUser);
        var newAccess = _tokenService.GenerateAccessToken(appUser, roles);
        var newRaw = _tokenService.GenerateRefreshToken();
        var newHash = _tokenService.HashToken(newRaw);

        _db.RefreshTokens.Add(new RefreshToken
        {
            UserId = appUser.Id,
            TokenHash = newHash,
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        });

        await _db.SaveChangesAsync(ct);

        Response.Cookies.Append("refresh_token", newRaw, new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.None,
            Expires = DateTimeOffset.UtcNow.AddDays(7)
        });

        return Ok(new { accessToken = newAccess });
    }

    // POST /api/v1/auth/logout
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (Request.Cookies.TryGetValue("refresh_token", out var rawToken))
        {
            var hash = _tokenService.HashToken(rawToken);
            var stored = await _db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash, ct);
            if (stored != null) stored.IsRevoked = true;
            await _db.SaveChangesAsync(ct);
        }
        Response.Cookies.Delete("refresh_token");
        return NoContent();
    }

    // GET /api/v1/auth/confirm-email
    [HttpGet("confirm-email")]
    public async Task<IActionResult> ConfirmEmail([FromQuery] Guid userId, [FromQuery] string token, CancellationToken ct)
    {
        var appUser = await _userManager.FindByIdAsync(userId.ToString());
        if (appUser == null)
            throw new AppException("User not found.", ErrorCodes.ResourceNotFound, StatusCodes.Status400BadRequest);

        var result = await _userManager.ConfirmEmailAsync(appUser, token);
        if (!result.Succeeded) ThrowIdentityError(result);

        var domainUser = await _db.Users.FindAsync(new object[] { userId }, ct);
        if (domainUser != null)
        {
            domainUser.EmailVerified = true;
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new { message = "Email confirmed successfully." });
    }

    // POST /api/v1/auth/forgot-password
    [EnableRateLimiting("auth-ip")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser != null)
        {
            var token = await _userManager.GeneratePasswordResetTokenAsync(appUser);
            var resetLink = $"/auth/reset-password?email={Uri.EscapeDataString(appUser.Email!)}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendPasswordResetAsync(appUser.Email!, appUser.FullName, resetLink, ct);
        }
        return NoContent();
    }

    // POST /api/v1/auth/reset-password
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null) return NoContent();

        var result = await _userManager.ResetPasswordAsync(appUser, dto.Token, dto.NewPassword);
        if (!result.Succeeded) ThrowIdentityError(result);

        // Revoke all refresh tokens
        var tokens = await _db.RefreshTokens.Where(r => r.UserId == appUser.Id && !r.IsRevoked).ToListAsync(ct);
        foreach (var t in tokens) t.IsRevoked = true;
        await _db.SaveChangesAsync(ct);

        return NoContent();
    }

    private static void ThrowIdentityError(IdentityResult result)
    {
        var errorsList = result.Errors.ToList();
        if (errorsList.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
        {
            throw new ConflictException(
                "An account with this email is already registered.",
                ErrorCodes.EmailAlreadyRegistered);
        }

        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var err in errorsList)
        {
            var field = MapIdentityField(err.Code);
            if (!grouped.TryGetValue(field, out var messages))
            {
                messages = [];
                grouped[field] = messages;
            }

            if (!messages.Contains(err.Description))
            {
                messages.Add(err.Description);
            }
        }

        throw new ValidationAppException(
            "One or more validation errors occurred.",
            grouped.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray(), StringComparer.Ordinal));
    }

    private static string MapIdentityField(string code)
    {
        if (code.Contains("Password", StringComparison.OrdinalIgnoreCase)) return "password";
        if (code.Contains("Email", StringComparison.OrdinalIgnoreCase)) return "email";
        if (code.Contains("Token", StringComparison.OrdinalIgnoreCase)) return "token";
        return "general";
    }

    private DateOnly GetCairoToday()
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var cairoNow = TimeZoneInfo.ConvertTimeFromUtc(
            utcNow,
            TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time"));
        return DateOnly.FromDateTime(cairoNow);
    }

    private static string GenerateLinkingCode()
    {
        var bytes = new byte[6];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes)[..8].ToUpperInvariant().Replace("+", "A").Replace("/", "B");
    }
}
