using System.Security.Cryptography;
using System.Text;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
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

    public AuthController(
        UserManager<AppUser> userManager,
        SignInManager<AppUser> signInManager,
        TokenService tokenService,
        CodeBacDbContext db,
        IEmailSender emailSender,
        ILogger<AuthController> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _tokenService = tokenService;
        _db = db;
        _emailSender = emailSender;
        _logger = logger;
    }

    // POST /api/v1/auth/register/student
    [HttpPost("register/student")]
    public async Task<IActionResult> RegisterStudent([FromBody] StudentRegisterDto dto)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();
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
                return BadRequest(result.Errors);

            await _userManager.AddToRoleAsync(appUser, "Student");

            var domainUser = new User
            {
                Id = appUser.Id,
                FullName = dto.FullName,
                Email = dto.Email,
                Role = Domain.Enums.UserRole.Student,
                EmailVerified = false,
                IsActive = true
            };
            if (!string.IsNullOrWhiteSpace(dto.Gender))
                domainUser.Gender = Enum.Parse<Domain.Enums.GenderType>(dto.Gender, ignoreCase: true);

            _db.Users.Add(domainUser);

            var profile = new StudentProfile { StudentId = appUser.Id };
            _db.StudentProfiles.Add(profile);

            var linkingCode = new ParentLinkingCode
            {
                StudentId = appUser.Id,
                Code = GenerateLinkingCode()
            };
            _db.ParentLinkingCodes.Add(linkingCode);

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            var token = await _userManager.GenerateEmailConfirmationTokenAsync(appUser);
            var confirmationLink = Url.Action(nameof(ConfirmEmail), "Auth", new { userId = appUser.Id, token }, Request.Scheme)
                ?? $"/api/v1/auth/confirm-email?userId={appUser.Id}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendEmailConfirmationAsync(appUser.Email!, appUser.FullName, confirmationLink);

            return StatusCode(201);
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    // POST /api/v1/auth/register/parent
    [HttpPost("register/parent")]
    public async Task<IActionResult> RegisterParent([FromBody] ParentRegisterDto dto)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var linkingRecord = await _db.ParentLinkingCodes
                .FirstOrDefaultAsync(x => x.Code == dto.LinkingCode && !x.IsUsed);

            if (linkingRecord == null)
                return BadRequest(new { message = "Invalid or already-used linking code." });

            var appUser = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = dto.Email,
                Email = dto.Email,
                FullName = dto.FullName
            };

            var result = await _userManager.CreateAsync(appUser, dto.Password);
            if (!result.Succeeded)
                return BadRequest(result.Errors);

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

            linkingRecord.IsUsed = true;
            linkingRecord.UsedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            return StatusCode(201);
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    // POST /api/v1/auth/login
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null)
            return Unauthorized(new { message = "Invalid credentials." });

        var domainUser = await _db.Users.FindAsync(appUser.Id);
        if (domainUser is { IsActive: false })
            return Unauthorized(new { message = "Account is suspended." });

        var result = await _signInManager.CheckPasswordSignInAsync(appUser, dto.Password, lockoutOnFailure: true);
        if (!result.Succeeded)
            return Unauthorized(new { message = "Invalid credentials." });

        // Update streak
        var streak = await _db.Streaks.FirstOrDefaultAsync(s => s.StudentId == appUser.Id);
        var cairoNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time"));
        var today = DateOnly.FromDateTime(cairoNow);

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

        var roles = await _userManager.GetRolesAsync(appUser);
        var accessToken = _tokenService.GenerateAccessToken(appUser, roles);
        var rawRefreshToken = _tokenService.GenerateRefreshToken();
        var tokenHash = _tokenService.HashToken(rawRefreshToken);

        _db.RefreshTokens.Add(new RefreshToken
        {
            UserId = appUser.Id,
            TokenHash = tokenHash,
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        });

        await _db.SaveChangesAsync();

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
    public async Task<IActionResult> Refresh()
    {
        if (!Request.Cookies.TryGetValue("refresh_token", out var rawToken))
            return Unauthorized();

        var hash = _tokenService.HashToken(rawToken);
        var stored = await _db.RefreshTokens
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.TokenHash == hash && !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow);

        if (stored == null)
            return Unauthorized();

        stored.IsRevoked = true;

        var appUser = await _userManager.FindByIdAsync(stored.UserId.ToString());
        if (appUser == null) return Unauthorized();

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

        await _db.SaveChangesAsync();

        Response.Cookies.Append("refresh_token", newRaw, new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.None,
            Expires = DateTimeOffset.UtcNow.AddDays(7)
        });

        return Ok(new { accessToken = newAccess });
    }

    // POST /api/v1/auth/logout
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (Request.Cookies.TryGetValue("refresh_token", out var rawToken))
        {
            var hash = _tokenService.HashToken(rawToken);
            var stored = await _db.RefreshTokens.FirstOrDefaultAsync(r => r.TokenHash == hash);
            if (stored != null) stored.IsRevoked = true;
            await _db.SaveChangesAsync();
        }
        Response.Cookies.Delete("refresh_token");
        return NoContent();
    }

    // GET /api/v1/auth/confirm-email
    [HttpGet("confirm-email")]
    public async Task<IActionResult> ConfirmEmail([FromQuery] Guid userId, [FromQuery] string token)
    {
        var appUser = await _userManager.FindByIdAsync(userId.ToString());
        if (appUser == null) return BadRequest(new { error = "User not found." });

        var result = await _userManager.ConfirmEmailAsync(appUser, token);
        if (!result.Succeeded) return BadRequest(result.Errors);

        var domainUser = await _db.Users.FindAsync(userId);
        if (domainUser != null)
        {
            domainUser.EmailVerified = true;
            await _db.SaveChangesAsync();
        }

        return Ok(new { message = "Email confirmed successfully." });
    }

    // POST /api/v1/auth/forgot-password
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser != null)
        {
            var token = await _userManager.GeneratePasswordResetTokenAsync(appUser);
            var resetLink = $"/auth/reset-password?email={Uri.EscapeDataString(appUser.Email!)}&token={Uri.EscapeDataString(token)}";
            await _emailSender.SendPasswordResetAsync(appUser.Email!, appUser.FullName, resetLink);
        }
        return NoContent();
    }

    // POST /api/v1/auth/reset-password
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
    {
        var appUser = await _userManager.FindByEmailAsync(dto.Email);
        if (appUser == null) return NoContent();

        var result = await _userManager.ResetPasswordAsync(appUser, dto.Token, dto.NewPassword);
        if (!result.Succeeded) return BadRequest(result.Errors);

        // Revoke all refresh tokens
        var tokens = await _db.RefreshTokens.Where(r => r.UserId == appUser.Id && !r.IsRevoked).ToListAsync();
        foreach (var t in tokens) t.IsRevoked = true;
        await _db.SaveChangesAsync();

        return NoContent();
    }

    private static string GenerateLinkingCode()
    {
        var bytes = new byte[6];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes)[..8].ToUpperInvariant().Replace("+", "A").Replace("/", "B");
    }
}
