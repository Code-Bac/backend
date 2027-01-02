using System.Data;
using System.Security.Claims;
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
using Microsoft.Extensions.Options;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController : ControllerBase
{
    private static readonly TimeSpan RefreshTokenSlidingLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan RefreshTokenFamilyMaxLifetime = TimeSpan.FromDays(30);

    private static readonly AppUser TimingDummyUser = new() { Id = Guid.Empty, UserName = "dummy", Email = "dummy@codebac.invalid" };
    private static readonly PasswordHasher<AppUser> TimingDummyHasher = new(
        Options.Create(new PasswordHasherOptions
        {
            CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
            IterationCount = 100_000
        }));
    private static readonly string TimingDummyHash = TimingDummyHasher.HashPassword(TimingDummyUser, "TimingEqualization!2026");

    private readonly UserManager<AppUser> _userManager;
    private readonly SignInManager<AppUser> _signInManager;
    private readonly TokenService _tokenService;
    private readonly CodeBacDbContext _db;
    private readonly IEmailSender _emailSender;
    private readonly IParentLinkingService _parentLinking;
    private readonly IUserSessionValidator _sessionValidator;
    private readonly IConfiguration _config;
    private readonly IHostEnvironment _env;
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
        IUserSessionValidator sessionValidator,
        IConfiguration config,
        IHostEnvironment env,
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
        _sessionValidator = sessionValidator;
        _config = config;
        _env = env;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentUser = currentUser;
    }

    // POST /api/v1/auth/register/student
    [EnableRateLimiting("auth-register")]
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

            var roleResult = await _userManager.AddToRoleAsync(appUser, "Student");
            if (!roleResult.Succeeded)
                ThrowIdentityError(roleResult);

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

        // Validate email availability before probing the linking code so duplicate-email
        // probes cannot be used as a non-consuming linking-code validity oracle.
        if (await _userManager.FindByEmailAsync(dto.Email) is not null)
        {
            throw new ConflictException(
                "An account with this email is already registered.",
                ErrorCodes.EmailAlreadyRegistered);
        }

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

            var roleResult = await _userManager.AddToRoleAsync(appUser, "Parent");
            if (!roleResult.Succeeded)
                ThrowIdentityError(roleResult);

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
            // Equalize PBKDF2 work on missing accounts to mitigate email timing enumeration.
            _ = TimingDummyHasher.VerifyHashedPassword(TimingDummyUser, TimingDummyHash, dto.Password);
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
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var currentStreak = 0;
        var longestStreak = 0;

        await using (var streakTx = await _db.Database.BeginTransactionAsync(ct))
        {
            await _db.AcquireAdvisoryLockAsync($"streak:{appUser.Id}", ct);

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
                    streak.UpdatedAt = utcNow;
                }
                else
                {
                    streak.CurrentStreak = 1;
                    streak.LastLoginDate = today;
                    streak.UpdatedAt = utcNow;
                }

                currentStreak = streak.CurrentStreak;
                longestStreak = streak.LongestStreak;
            }

            _db.RefreshTokens.Add(new RefreshToken
            {
                UserId = appUser.Id,
                FamilyId = familyId,
                TokenHash = tokenHash,
                ExpiresAt = utcNow.Add(RefreshTokenSlidingLifetime),
                FamilyExpiresAt = utcNow.Add(RefreshTokenFamilyMaxLifetime)
            });

            await _db.SaveChangesAsync(ct);
            await streakTx.CommitAsync(ct);
        }

        AppendRefreshCookie(rawRefreshToken, utcNow.Add(RefreshTokenSlidingLifetime));
        _logger.LogInformation("Auth {Event} succeeded for user {UserId} with role {Role}.", "login", appUser.Id, primaryRole);

        return Ok(new AuthResponseDto(
            AccessToken: accessToken,
            ExpiresIn: _tokenService.AccessTokenExpiresInSeconds,
            User: new AuthUserDto(appUser.Id, appUser.FullName, primaryRole),
            Streak: new AuthStreakDto(currentStreak, longestStreak)));
    }

    // POST /api/v1/auth/refresh
    [EnableRateLimiting("auth-session")]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        EnforceCookieCsrfGuard();

        if (!Request.Cookies.TryGetValue(RefreshCookieOptions.CookieName, out var rawToken) || string.IsNullOrWhiteSpace(rawToken))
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

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var familyExpiresAt = stored.FamilyExpiresAt == default
            ? stored.CreatedAt.Add(RefreshTokenFamilyMaxLifetime)
            : stored.FamilyExpiresAt;

        if (stored.ExpiresAt <= utcNow || familyExpiresAt <= utcNow)
        {
            DeleteRefreshCookie();
            throw new AppException("Authentication is required.", ErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized);
        }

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
        var slidingExpiry = utcNow.Add(RefreshTokenSlidingLifetime);
        var nextExpiry = slidingExpiry <= familyExpiresAt ? slidingExpiry : familyExpiresAt;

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
                ExpiresAt = nextExpiry,
                FamilyExpiresAt = familyExpiresAt
            });

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        AppendRefreshCookie(newRaw, nextExpiry);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId} family {FamilyId}.", "refresh", stored.UserId, stored.FamilyId);

        return Ok(new
        {
            accessToken = newAccess,
            expiresIn = _tokenService.AccessTokenExpiresInSeconds
        });
    }

    // POST /api/v1/auth/logout
    [EnableRateLimiting("auth-session")]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        EnforceCookieCsrfGuard();

        Guid? loggedOutUserId = null;
        if (Request.Cookies.TryGetValue(RefreshCookieOptions.CookieName, out var rawToken) &&
            !string.IsNullOrWhiteSpace(rawToken))
        {
            var hash = _tokenService.HashToken(rawToken);
            var stored = await _db.RefreshTokens
                .AsNoTracking()
                .Where(r => r.TokenHash == hash)
                .Select(r => new { r.UserId, r.FamilyId })
                .FirstOrDefaultAsync(ct);

            if (stored != null)
            {
                await RevokeTokenFamilyAsync(stored.FamilyId, ct);
                loggedOutUserId = stored.UserId;
            }
        }
        DeleteRefreshCookie();
        _logger.LogInformation("Auth {Event} succeeded for user {UserId}.", "logout", loggedOutUserId);
        return NoContent();
    }

    // POST /api/v1/auth/verify-email
    [EnableRateLimiting("auth-ip")]
    [HttpPost("verify-email")]
    public Task<IActionResult> VerifyEmail([FromBody] VerifyEmailDto dto, CancellationToken ct) =>
        VerifyEmailCoreAsync(dto.UserId, dto.Token, ct);

    // GET /api/v1/auth/confirm-email (legacy alias)
    [EnableRateLimiting("auth-ip")]
    [HttpGet("confirm-email")]
    public Task<IActionResult> ConfirmEmail([FromQuery] Guid userId, [FromQuery] string token, CancellationToken ct) =>
        VerifyEmailCoreAsync(userId, token, ct);

    private async Task<IActionResult> VerifyEmailCoreAsync(Guid userId, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new AppException(
                "Invalid or expired verification token.",
                ErrorCodes.ValidationError,
                StatusCodes.Status400BadRequest);
        }

        var appUser = await _userManager.FindByIdAsync(userId.ToString());
        if (appUser == null)
        {
            throw new AppException(
                "Invalid or expired verification token.",
                ErrorCodes.ValidationError,
                StatusCodes.Status400BadRequest);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var result = await _userManager.ConfirmEmailAsync(appUser, token);
        if (!result.Succeeded)
        {
            throw new AppException(
                "Invalid or expired verification token.",
                ErrorCodes.ValidationError,
                StatusCodes.Status400BadRequest);
        }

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
    [EnableRateLimiting("auth-change-password")]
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

        if (await _userManager.IsLockedOutAsync(appUser))
        {
            throw new AppException(
                "Account is temporarily locked due to too many failed attempts.",
                ErrorCodes.AccountLocked,
                StatusCodes.Status429TooManyRequests);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var result = await _userManager.ChangePasswordAsync(appUser, dto.CurrentPassword, dto.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code.Equals("PasswordMismatch", StringComparison.OrdinalIgnoreCase)))
            {
                await _userManager.AccessFailedAsync(appUser);
            }
            ThrowIdentityError(result);
        }

        if (appUser.AccessFailedCount > 0)
        {
            await _userManager.ResetAccessFailedCountAsync(appUser);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        Guid? currentFamilyId = null;
        if (Request.Cookies.TryGetValue(RefreshCookieOptions.CookieName, out var rawToken) && !string.IsNullOrWhiteSpace(rawToken))
        {
            var currentHash = _tokenService.HashToken(rawToken);
            currentFamilyId = await _db.RefreshTokens
                .Where(r => r.UserId == appUser.Id && r.TokenHash == currentHash && !r.IsRevoked && r.ExpiresAt > utcNow)
                .Select(r => (Guid?)r.FamilyId)
                .FirstOrDefaultAsync(ct);
        }

        // Revoke all other sessions while preserving the active session's refresh token family.
        await _db.RefreshTokens
            .Where(r => r.UserId == appUser.Id && !r.IsRevoked && (currentFamilyId == null || r.FamilyId != currentFamilyId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRevoked, true), ct);

        await tx.CommitAsync(ct);
        _sessionValidator.InvalidateUser(appUser.Id);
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
            var frontendBase = ResolveFrontendBaseUrl();
            var resetLink = $"{frontendBase}/auth/reset-password?email={Uri.EscapeDataString(appUser.Email!)}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendPasswordResetAsync(appUser.Email!, appUser.FullName, resetLink, ct);
        }
        _logger.LogInformation("Auth {Event} processed.", "forgot_password");
        return NoContent();
    }

    // POST /api/v1/auth/reset-password
    [EnableRateLimiting("auth-ip")]
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto, CancellationToken ct)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null)
        {
            // Uniform 400 response matches invalid-token failures so unregistered emails cannot be enumerated.
            throw new AppException(
                "Invalid or expired password reset request.",
                ErrorCodes.ValidationError,
                StatusCodes.Status400BadRequest);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var result = await _userManager.ResetPasswordAsync(appUser, dto.Token, dto.NewPassword);
        if (!result.Succeeded)
        {
            var onlyPasswordPolicyErrors = result.Errors.All(e =>
                e.Code.Contains("Password", StringComparison.OrdinalIgnoreCase));
            if (onlyPasswordPolicyErrors)
            {
                ThrowIdentityError(result);
            }

            throw new AppException(
                "Invalid or expired password reset request.",
                ErrorCodes.ValidationError,
                StatusCodes.Status400BadRequest);
        }

        // Revoke all refresh tokens atomically.
        await _db.RefreshTokens
            .Where(r => r.UserId == appUser.Id && !r.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRevoked, true), ct);

        await tx.CommitAsync(ct);
        _sessionValidator.InvalidateUser(appUser.Id);
        _logger.LogInformation("Auth {Event} succeeded for user {UserId}.", "reset_password", appUser.Id);

        return NoContent();
    }

    private void EnforceCookieCsrfGuard()
    {
        // Option 2A: enforce Origin (or Referer fallback) against Cors:AllowedOrigins
        // in non-Development/non-Testing environments to block cross-site simple POST CSRF
        // on SameSite=None refresh cookies without requiring frontend changes.
        if (_env.IsDevelopment() || _env.IsEnvironment("Testing"))
        {
            return;
        }

        var allowed = (_config.GetSection("Cors:AllowedOrigins").Get<string[]>()
                       ?? ["https://codebac.vercel.app"])
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Select(o => o.Trim().TrimEnd('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (Request.Headers.Origin.Count > 1)
        {
            _logger.LogWarning("Auth CSRF origin check rejected request to {Path} with multiple Origin headers.", Request.Path);
            throw new ForbiddenException("Cross-site request origin is not allowed.");
        }

        var candidateOrigin = Request.Headers.Origin.FirstOrDefault()?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(candidateOrigin))
        {
            var referer = Request.Headers.Referer.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri))
            {
                candidateOrigin = $"{refUri.Scheme}://{refUri.Authority}".TrimEnd('/');
            }
        }

        if (string.IsNullOrEmpty(candidateOrigin) || !allowed.Contains(candidateOrigin))
        {
            _logger.LogWarning("Auth CSRF origin check rejected request to {Path} with origin '{Origin}'.",
                Request.Path, candidateOrigin ?? "<missing>");
            throw new ForbiddenException("Cross-site request origin is not allowed.");
        }
    }

    private string ResolveFrontendBaseUrl()
    {
        var configured = _config["Frontend:BaseUrl"]?.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(configured) &&
            Uri.TryCreate(configured, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || (_env.IsDevelopment() && uri.Scheme == Uri.UriSchemeHttp)))
        {
            return configured;
        }

        return _env.IsDevelopment() ? "http://localhost:3000" : "https://codebac.vercel.app";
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
        var frontendBase = ResolveFrontendBaseUrl();
        var confirmationLink = $"{frontendBase}/auth/confirm-email?userId={appUser.Id}&token={Uri.EscapeDataString(token)}";
        await _emailSender.SendEmailConfirmationAsync(appUser.Email!, appUser.FullName, confirmationLink, ct);
    }

    private void AppendRefreshCookie(string rawToken, DateTime? expiresUtc = null)
    {
        Response.Cookies.Append(
            RefreshCookieOptions.CookieName,
            rawToken,
            RefreshCookieOptions.Build(expiresUtc ?? DateTimeOffset.UtcNow.Add(RefreshTokenSlidingLifetime)));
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
