using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authorization;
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
    private readonly IParentLinkingService _parentLinking;
    private readonly ILogger<AuthController> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ICurrentUserService? _currentUser;

    public AuthController(
        UserManager<AppUser> userManager,
        SignInManager<AppUser> signInManager,
        TokenService tokenService,
        CodeBacDbContext db,
        IEmailSender emailSender,
        IParentLinkingService parentLinking,
        ILogger<AuthController> logger,
        TimeProvider? timeProvider = null,
        ICurrentUserService? currentUser = null)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _tokenService = tokenService;
        _db = db;
        _emailSender = emailSender;
        _parentLinking = parentLinking;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentUser = currentUser;
    }

    // POST /api/v1/auth/register/student
    [HttpPost("register/student")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IActionResult> RegisterStudent([FromBody] StudentRegisterDto dto, CancellationToken ct)
    {
        ValidatePasswordConfirmation(dto.Password, dto.ConfirmPassword);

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

            // NFR-SECU-003: never collect Gender at registration; only via profile update.
            var domainUser = new User
            {
                Id = appUser.Id,
                FullName = dto.FullName,
                Email = dto.Email,
                Role = Domain.Enums.UserRole.Student,
                EmailVerified = false,
                IsActive = true
            };

            _db.Users.Add(domainUser);

            var profile = new StudentProfile
            {
                StudentId = appUser.Id,
                LeaderboardOptIn = true
            };
            _db.StudentProfiles.Add(profile);

            var linkingCode = _parentLinking.CreateInitialCode(appUser.Id, _timeProvider.GetUtcNow().UtcDateTime);
            _db.ParentLinkingCodes.Add(linkingCode);

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await SendEmailConfirmationLinkAsync(appUser, ct);
            _logger.LogInformation("Auth {Event} succeeded for user {UserId} with role {Role}.", "register_student", appUser.Id, "student");

            return StatusCode(201);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // POST /api/v1/auth/register/parent
    [ServiceFilter(typeof(ParentLinkingRateLimitFilter))]
    [HttpPost("register/parent")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IActionResult> RegisterParent([FromBody] ParentRegisterDto dto, CancellationToken ct)
    {
        ValidatePasswordConfirmation(dto.Password, dto.ConfirmPassword);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var studentId = await _parentLinking.ClaimCodeForNewParentAsync(
                dto.LinkingCode,
                _timeProvider.GetUtcNow().UtcDateTime,
                ct);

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
                StudentId = studentId
            };
            _db.ParentStudentRelationships.Add(relationship);

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await SendEmailConfirmationLinkAsync(appUser, ct);
            _logger.LogInformation("Auth {Event} succeeded for user {UserId} with role {Role}.", "register_parent", appUser.Id, "parent");

            return StatusCode(201);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // POST /api/v1/auth/resend-verification (plus legacy /resend-confirmation alias)
    [EnableRateLimiting("auth-resend")] // anti email-bombing (closes the Task 2.6 TODO)
    [HttpPost("resend-verification")]
    [HttpPost("resend-confirmation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResendVerification([FromBody] ResendConfirmationDto dto, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(dto.Email))
        {
            var appUser = await _userManager.FindByEmailAsync(dto.Email);
            if (appUser != null && !await _userManager.IsEmailConfirmedAsync(appUser))
            {
                await SendEmailConfirmationLinkAsync(appUser, ct);
            }
        }

        _logger.LogInformation("Auth {Event} processed.", "resend_verification");
        return NoContent();
    }

    // POST /api/v1/auth/login
    [EnableRateLimiting("auth-ip")]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null)
        {
            _logger.LogWarning("Auth {Event} failed ({Reason}).", "login", "invalid_credentials");
            throw new AppException("Invalid credentials.", ErrorCodes.InvalidCredentials, StatusCodes.Status401Unauthorized);
        }

        if (await _userManager.IsLockedOutAsync(appUser))
        {
            _logger.LogWarning("Auth {Event} blocked ({Reason}) for user {UserId}.", "login", "account_locked", appUser.Id);
            throw new AppException(
                "Account is temporarily locked due to too many failed login attempts.",
                ErrorCodes.AccountLocked,
                StatusCodes.Status429TooManyRequests);
        }

        var passwordValid = await _userManager.CheckPasswordAsync(appUser, dto.Password);
        if (!passwordValid)
        {
            await _userManager.AccessFailedAsync(appUser);
            if (await _userManager.IsLockedOutAsync(appUser))
            {
                _logger.LogWarning("Auth {Event} blocked ({Reason}) for user {UserId}.", "login", "account_locked", appUser.Id);
                throw new AppException(
                    "Account is temporarily locked due to too many failed login attempts.",
                    ErrorCodes.AccountLocked,
                    StatusCodes.Status429TooManyRequests);
            }

            _logger.LogWarning("Auth {Event} failed ({Reason}) for user {UserId}.", "login", "invalid_credentials", appUser.Id);
            throw new AppException("Invalid credentials.", ErrorCodes.InvalidCredentials, StatusCodes.Status401Unauthorized);
        }

        if (appUser.AccessFailedCount > 0)
        {
            await _userManager.ResetAccessFailedCountAsync(appUser);
        }

        // Enforce account status and email verification only after password check so account state
        // is never enumerated without valid credentials.
        var domainUser = await _db.Users.FindAsync(new object[] { appUser.Id }, ct);
        if (domainUser is { IsActive: false })
        {
            _logger.LogWarning("Auth {Event} blocked ({Reason}) for user {UserId}.", "login", "account_suspended", appUser.Id);
            throw new ForbiddenException("Account is suspended.", ErrorCodes.AccountSuspended);
        }

        if (!appUser.EmailConfirmed)
        {
            _logger.LogWarning("Auth {Event} blocked ({Reason}) for user {UserId}.", "login", "email_not_verified", appUser.Id);
            throw new ForbiddenException("Email address has not been verified.", ErrorCodes.EmailNotVerified);
        }

        var roles = await _userManager.GetRolesAsync(appUser);
        var primaryRole = (roles.FirstOrDefault() ?? string.Empty).ToLowerInvariant();
        var accessToken = _tokenService.GenerateAccessToken(appUser, roles);
        var rawRefreshToken = _tokenService.GenerateRefreshToken();
        var tokenHash = _tokenService.HashToken(rawRefreshToken);
        var familyId = Guid.NewGuid();

        var currentStreak = 0;
        var longestStreak = 0;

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

                currentStreak = streak.CurrentStreak;
                longestStreak = streak.LongestStreak;
            }

            _db.RefreshTokens.Add(new RefreshToken
            {
                UserId = appUser.Id,
                FamilyId = familyId,
                TokenHash = tokenHash,
                ExpiresAt = DateTime.UtcNow.AddDays(7)
            });

            await _db.SaveChangesAsync(ct);
            await streakTx.CommitAsync(ct);
        }

        AppendRefreshCookie(rawRefreshToken);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId} with role {Role}.", "login", appUser.Id, primaryRole);

        return Ok(new AuthResponseDto(
            AccessToken: accessToken,
            ExpiresIn: _tokenService.AccessTokenExpiresInSeconds,
            User: new AuthUserDto(appUser.Id, appUser.FullName, primaryRole),
            Streak: new AuthStreakDto(currentStreak, longestStreak)));
    }

    // POST /api/v1/auth/refresh
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        if (!Request.Cookies.TryGetValue("refresh_token", out var rawToken) || string.IsNullOrWhiteSpace(rawToken))
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        var hash = _tokenService.HashToken(rawToken);
        var stored = await _db.RefreshTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.TokenHash == hash, ct);

        if (stored == null)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        // Reuse detection: replaying any rotated/revoked token invalidates the entire family.
        if (stored.IsRevoked)
        {
            await RevokeOnReuseAsync(stored.UserId, stored.FamilyId, ct);
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);
        }

        if (stored.ExpiresAt <= DateTime.UtcNow)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        var appUser = await _userManager.FindByIdAsync(stored.UserId.ToString());
        if (appUser == null)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        // Suspended or unverified accounts must not rotate refresh tokens.
        var refreshDomainUser = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == stored.UserId, ct);
        if (refreshDomainUser is { IsActive: false })
            throw new ForbiddenException("Account is suspended.", ErrorCodes.AccountSuspended);

        if (!appUser.EmailConfirmed)
            throw new ForbiddenException("Email address has not been verified.", ErrorCodes.EmailNotVerified);

        var roles = await _userManager.GetRolesAsync(appUser);
        var newAccess = _tokenService.GenerateAccessToken(appUser, roles);
        var newRaw = _tokenService.GenerateRefreshToken();
        var newHash = _tokenService.HashToken(newRaw);

        await using (var tx = await _db.Database.BeginTransactionAsync(ct))
        {
            // Atomic claim guarantees concurrent replay of the same active token trips family revocation.
            var claimed = await _db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE ""REFRESH_TOKENS""
                SET is_revoked = true
                WHERE token_id = {stored.Id} AND is_revoked = false;", ct);

            if (claimed == 0)
            {
                await RevokeOnReuseAsync(stored.UserId, stored.FamilyId, ct);
                await tx.CommitAsync(ct);
                throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);
            }

            _db.RefreshTokens.Add(new RefreshToken
            {
                UserId = appUser.Id,
                FamilyId = stored.FamilyId,
                TokenHash = newHash,
                ExpiresAt = DateTime.UtcNow.AddDays(7)
            });

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        AppendRefreshCookie(newRaw);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId} family {FamilyId}.", "refresh", stored.UserId, stored.FamilyId);

        return Ok(new
        {
            accessToken = newAccess,
            expiresIn = _tokenService.AccessTokenExpiresInSeconds
        });
    }

    // POST /api/v1/auth/logout
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        Guid? loggedOutUserId = null;
        if (Request.Cookies.TryGetValue("refresh_token", out var rawToken))
        {
            var hash = _tokenService.HashToken(rawToken);
            var stored = await _db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash, ct);
            if (stored != null)
            {
                stored.IsRevoked = true;
                loggedOutUserId = stored.UserId;
            }
            await _db.SaveChangesAsync(ct);
        }
        DeleteRefreshCookie();
        _logger.LogInformation("Auth {Event} succeeded for user {UserId}.", "logout", loggedOutUserId);
        return NoContent();
    }

    // POST /api/v1/auth/verify-email
    [HttpPost("verify-email")]
    public Task<IActionResult> VerifyEmail([FromBody] VerifyEmailDto dto, CancellationToken ct) =>
        VerifyEmailCoreAsync(dto.UserId, dto.Token, ct);

    // GET /api/v1/auth/confirm-email (legacy alias)
    [HttpGet("confirm-email")]
    public Task<IActionResult> ConfirmEmail([FromQuery] Guid userId, [FromQuery] string token, CancellationToken ct) =>
        VerifyEmailCoreAsync(userId, token, ct);

    private async Task<IActionResult> VerifyEmailCoreAsync(Guid userId, string token, CancellationToken ct)
    {
        var appUser = await _userManager.FindByIdAsync(userId.ToString());
        if (appUser == null)
            throw new AppException("User not found.", ErrorCodes.ResourceNotFound, StatusCodes.Status400BadRequest);

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var result = await _userManager.ConfirmEmailAsync(appUser, token);
        if (!result.Succeeded) ThrowIdentityError(result);

        var domainUser = await _db.Users.FindAsync(new object[] { userId }, ct);
        if (domainUser != null)
        {
            domainUser.EmailVerified = true;
            await _db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId}.", "verify_email", userId);

        return Ok(new { message = "Email confirmed successfully." });
    }

    // POST /api/v1/auth/change-password
    [Authorize]
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto, CancellationToken ct)
    {
        if (dto.ConfirmPassword is not null)
        {
            ValidatePasswordConfirmation(dto.NewPassword, dto.ConfirmPassword);
        }

        var userId = ResolveCurrentUserId();
        if (userId == Guid.Empty)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        var appUser = await _userManager.FindByIdAsync(userId.ToString());
        if (appUser == null)
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var result = await _userManager.ChangePasswordAsync(appUser, dto.CurrentPassword, dto.NewPassword);
        if (!result.Succeeded) ThrowIdentityError(result);

        Guid? currentFamilyId = null;
        if (Request.Cookies.TryGetValue(RefreshCookieOptions.CookieName, out var rawToken) && !string.IsNullOrWhiteSpace(rawToken))
        {
            var currentHash = _tokenService.HashToken(rawToken);
            currentFamilyId = await _db.RefreshTokens
                .Where(r => r.UserId == appUser.Id && r.TokenHash == currentHash && !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow)
                .Select(r => (Guid?)r.FamilyId)
                .FirstOrDefaultAsync(ct);
        }

        // Revoke all other sessions while preserving the active session's refresh token family.
        await _db.RefreshTokens
            .Where(r => r.UserId == appUser.Id && !r.IsRevoked && (currentFamilyId == null || r.FamilyId != currentFamilyId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRevoked, true), ct);

        await tx.CommitAsync(ct);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId}.", "change_password", appUser.Id);

        return NoContent();
    }

    // POST /api/v1/auth/forgot-password
    [EnableRateLimiting("auth-ip")]
    [HttpPost("forgot-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser != null)
        {
            var token = await _userManager.GeneratePasswordResetTokenAsync(appUser);
            var resetLink = $"/auth/reset-password?email={Uri.EscapeDataString(appUser.Email!)}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendPasswordResetAsync(appUser.Email!, appUser.FullName, resetLink, ct);
        }
        _logger.LogInformation("Auth {Event} processed.", "forgot_password");
        return NoContent();
    }

    // POST /api/v1/auth/reset-password
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null) return NoContent();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var result = await _userManager.ResetPasswordAsync(appUser, dto.Token, dto.NewPassword);
        if (!result.Succeeded) ThrowIdentityError(result);

        // Revoke all refresh tokens
        var tokens = await _db.RefreshTokens.Where(r => r.UserId == appUser.Id && !r.IsRevoked).ToListAsync(ct);
        foreach (var t in tokens) t.IsRevoked = true;
        await _db.SaveChangesAsync(ct);

        await tx.CommitAsync(ct);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId}.", "reset_password", appUser.Id);

        return NoContent();
    }

    private Guid ResolveCurrentUserId()
    {
        if (_currentUser is { UserId: var currentId } && currentId != Guid.Empty)
        {
            return currentId;
        }

        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(idClaim, out var guid) ? guid : Guid.Empty;
    }

    private async Task SendEmailConfirmationLinkAsync(AppUser appUser, CancellationToken ct)
    {
        var token = await _userManager.GenerateEmailConfirmationTokenAsync(appUser);
        var scheme = Request?.Scheme ?? "https";
        var confirmationLink = Url?.Action(nameof(ConfirmEmail), "Auth", new { userId = appUser.Id, token }, scheme)
            ?? $"/api/v1/auth/confirm-email?userId={appUser.Id}&token={Uri.EscapeDataString(token)}";
        await _emailSender.SendEmailConfirmationAsync(appUser.Email!, appUser.FullName, confirmationLink, ct);
    }

    private void AppendRefreshCookie(string rawToken)
    {
        Response.Cookies.Append(
            RefreshCookieOptions.CookieName,
            rawToken,
            RefreshCookieOptions.Build(DateTimeOffset.UtcNow.AddDays(7)));
    }

    private void DeleteRefreshCookie()
    {
        Response.Cookies.Delete(
            RefreshCookieOptions.CookieName,
            RefreshCookieOptions.Build());
    }

    private async Task RevokeOnReuseAsync(Guid userId, Guid familyId, CancellationToken ct)
    {
        await RevokeTokenFamilyAsync(familyId, ct);
        DeleteRefreshCookie();
        _logger.LogWarning("Auth {Event}: refresh token reuse detected for user {UserId}, family {FamilyId}. Family revoked.", "refresh_reuse_revoked", userId, familyId);
    }

    private Task RevokeTokenFamilyAsync(Guid familyId, CancellationToken ct) =>
        _db.RefreshTokens
            .Where(r => r.FamilyId == familyId && !r.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRevoked, true), ct);

    private static void ValidatePasswordConfirmation(string password, string confirmPassword)
    {
        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["confirmPassword"] = ["Passwords do not match."] });
        }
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
        if (code.Contains("PasswordMismatch", StringComparison.OrdinalIgnoreCase)) return "currentPassword";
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
}
