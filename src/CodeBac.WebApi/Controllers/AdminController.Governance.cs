using System.Data;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Admin;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

public partial class AdminController
{
    // GET /api/v1/admin/audit-log?page=1&pageSize=20&action=&userId=
    [HttpGet("audit-log")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<PagedResult<AuditLogDto>>> GetAuditLog(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        [FromQuery] string? action = null,
        [FromQuery] Guid? userId = null,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.AuditLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(action))
        {
            var normalizedAction = action.Trim().ToUpperInvariant();
            query = query.Where(a => a.Action == normalizedAction);
        }

        if (userId.HasValue)
        {
            query = query.Where(a => a.UserId == userId.Value);
        }

        var rowPage = await query
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Select(a => new AuditLogRow(
                a.Id,
                a.UserId,
                a.User != null ? a.User.Email : null,
                a.Action,
                a.Details,
                a.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        var items = rowPage.Items
            .Select(r => new AuditLogDto(
                r.Id,
                r.UserId,
                r.UserEmail,
                r.Action,
                r.Details,
                TryExtractCorrelationId(r.Details),
                r.CreatedAt))
            .ToList();

        return Ok(new PagedResult<AuditLogDto>
        {
            Items = items,
            TotalCount = rowPage.TotalCount,
            Page = rowPage.Page,
            PageSize = rowPage.PageSize
        });
    }

    private sealed record AuditLogRow(
        Guid Id,
        Guid? UserId,
        string? UserEmail,
        string Action,
        string? Details,
        DateTime CreatedAt);

    private static string? TryExtractCorrelationId(string? details)
    {
        if (string.IsNullOrWhiteSpace(details))
        {
            return null;
        }

        var trimmed = details.TrimStart();
        if (!trimmed.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("correlationId", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (JsonException)
        {
            // Legacy non-JSON details rows simply omit a structured correlation id.
        }

        return null;
    }

    // POST /api/v1/admin/users/{id}/suspend
    [HttpPost("users/{id:guid}/suspend")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> SuspendUser(Guid id, CancellationToken ct = default) =>
        SetUserActiveStateAsync(id, isActive: false, "USER_SUSPENDED", ErrorCodes.ValidationError, ct);

    // POST /api/v1/admin/users/{id}/ban
    [HttpPost("users/{id:guid}/ban")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> BanUser(Guid id, CancellationToken ct = default) =>
        SetUserActiveStateAsync(id, isActive: false, "USER_BANNED", ErrorCodes.ValidationError, ct);

    // POST /api/v1/admin/users/{id}/reactivate
    [HttpPost("users/{id:guid}/reactivate")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> ReactivateUser(Guid id, CancellationToken ct = default) =>
        SetUserActiveStateAsync(id, isActive: true, "USER_REACTIVATED", ErrorCodes.ValidationError, ct);

    // POST /api/v1/admin/users/{id}/promote-reviewer
    [HttpPost("users/{id:guid}/promote-reviewer")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<AdminUserDto>> PromoteToReviewer(Guid id, CancellationToken ct = default)
    {
        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.AcquireAdvisoryLockAsync($"user-role:{id}", ct);

        var user = await _db.Users
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == id, ct);

        if (user is null)
        {
            throw new NotFoundException("User", id);
        }

        if (id == adminId || user.Role == UserRole.Admin)
        {
            throw new ForbiddenException("Administrator accounts cannot be demoted to reviewer via this endpoint.");
        }

        if (!user.IsActive || !user.EmailVerified)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["userId"] = ["Only active, email-verified accounts can be promoted to reviewer."]
                },
                ErrorCodes.ValidationError);
        }

        var appUser = await _userManager.FindByIdAsync(id.ToString());
        if (appUser is not null)
        {
            var currentRoles = await _userManager.GetRolesAsync(appUser);
            var rolesToRemove = currentRoles
                .Where(r => !string.Equals(r, nameof(UserRole.Reviewer), StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (rolesToRemove.Length > 0)
            {
                var removeResult = await _userManager.RemoveFromRolesAsync(appUser, rolesToRemove);
                if (!removeResult.Succeeded)
                {
                    var msg = string.Join("; ", removeResult.Errors.Select(e => e.Description));
                    throw new InvalidOperationException($"Failed to remove existing roles from user '{id}': {msg}");
                }
            }

            if (!currentRoles.Any(r => string.Equals(r, nameof(UserRole.Reviewer), StringComparison.OrdinalIgnoreCase)))
            {
                var addResult = await _userManager.AddToRoleAsync(appUser, nameof(UserRole.Reviewer));
                if (!addResult.Succeeded)
                {
                    var msg = string.Join("; ", addResult.Errors.Select(e => e.Description));
                    throw new InvalidOperationException($"Failed to assign Reviewer role to user '{id}': {msg}");
                }
            }
            if (rolesToRemove.Length > 0 || !currentRoles.Any(r => string.Equals(r, nameof(UserRole.Reviewer), StringComparison.OrdinalIgnoreCase)))
            {
                await _userManager.UpdateSecurityStampAsync(appUser);
            }
        }

        var promoted = false;
        if (user.Role != UserRole.Reviewer)
        {
            var previousRole = user.Role.ToString().ToLowerInvariant();
            user.Role = UserRole.Reviewer;
            promoted = true;

            await _db.RefreshTokens
                .Where(t => t.UserId == id && !t.IsRevoked)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true), ct);

            _db.AuditLogs.Add(new AuditLog
            {
                UserId = adminId,
                Action = "USER_PROMOTED_TO_REVIEWER",
                Details = JsonSerializer.Serialize(new
                {
                    targetUserId = id,
                    previousRole,
                    newRole = "reviewer",
                    correlationId = CorrelationContext.Current
                }, SnapshotOptions),
                CreatedAt = now
            });
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (promoted)
        {
            _sessionValidator.InvalidateUser(id);
            _logger.LogInformation(
                "Admin action {Action}: user {TargetUser} promoted to reviewer by admin {AdminId}.",
                "USER_PROMOTED_TO_REVIEWER", id, adminId);
        }

        return Ok(new AdminUserDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Role.ToString().ToLowerInvariant(),
            user.EmailVerified,
            user.IsActive,
            user.StudentProfile?.TotalPoints ?? 0,
            user.CreatedAt,
            user.IsActive ? "active" : "suspended"));
    }

    // POST /api/v1/admin/reviewers
    [HttpPost("reviewers")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(typeof(ReviewerAccountDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ReviewerAccountDto>> CreateReviewer(
        [FromBody] CreateReviewerRequest request,
        CancellationToken ct = default)
    {
        var adminId = RequireAdmin();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request is null || string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 100)
        {
            errors["fullName"] = ["Full name is required and cannot exceed 100 characters."];
        }
        var emailAttr = new System.ComponentModel.DataAnnotations.EmailAddressAttribute();
        if (request is null || string.IsNullOrWhiteSpace(request.Email) ||
            request.Email.Trim().Length > 256 || !emailAttr.IsValid(request.Email.Trim()))
        {
            errors["email"] = ["A valid email address (max 256 characters) is required."];
        }
        if (request is null || string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
        {
            errors["password"] = ["Password is required and cannot exceed 128 characters."];
        }
        if (errors.Count > 0)
        {
            throw new ValidationAppException("One or more validation errors occurred.", errors, ErrorCodes.ValidationError);
        }

        var email = request!.Email.Trim();
        var normalizedEmail = email.ToLowerInvariant();
        var fullName = request.FullName.Trim();

        if (await _userManager.FindByEmailAsync(email) is not null ||
            await _db.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail, ct))
        {
            throw new ConflictException("Email address is already registered.", ErrorCodes.EmailAlreadyRegistered);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var appUser = new AppUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            FullName = fullName,
            EmailConfirmed = true
        };

        var createResult = await _userManager.CreateAsync(appUser, request.Password);
        if (!createResult.Succeeded)
        {
            if (createResult.Errors.Any(e =>
                    e.Code is "DuplicateEmail" or "DuplicateUserName"))
            {
                throw new ConflictException("Email address is already registered.", ErrorCodes.EmailAlreadyRegistered);
            }

            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["password"] = createResult.Errors.Select(e => e.Description).ToArray()
                },
                ErrorCodes.ValidationError);
        }

        var roleResult = await _userManager.AddToRoleAsync(appUser, nameof(UserRole.Reviewer));
        if (!roleResult.Succeeded)
        {
            var msg = string.Join("; ", roleResult.Errors.Select(e => e.Description));
            throw new InvalidOperationException($"Failed to assign Reviewer role: {msg}");
        }

        _db.Users.Add(new User
        {
            Id = appUser.Id,
            FullName = fullName,
            Email = email,
            Role = UserRole.Reviewer,
            EmailVerified = true,
            IsActive = true,
            CreatedAt = now
        });

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = "REVIEWER_CREATED",
            Details = JsonSerializer.Serialize(new
            {
                targetUserId = appUser.Id,
                email,
                role = "reviewer",
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        _logger.LogInformation(
            "Admin action {Action}: reviewer {TargetUser} created by admin {AdminId}.",
            "REVIEWER_CREATED", appUser.Id, adminId);

        return StatusCode(StatusCodes.Status201Created, new ReviewerAccountDto(
            appUser.Id,
            fullName,
            email,
            "reviewer",
            true,
            now));
    }

    private async Task<IActionResult> SetUserActiveStateAsync(
        Guid id,
        bool isActive,
        string auditAction,
        string selfErrorCode,
        CancellationToken ct)
    {
        var adminId = RequireAdmin();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            throw new NotFoundException("User", id);
        }

        if (user.Id == adminId && !isActive)
        {
            if (selfErrorCode == ErrorCodes.ValidationError)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["userId"] = ["Administrators cannot suspend or ban themselves."]
                    },
                    ErrorCodes.ValidationError);
            }

            throw new AppException("Administrators cannot suspend themselves.", selfErrorCode, StatusCodes.Status400BadRequest);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        user.IsActive = isActive;

        if (!isActive)
        {
            await _db.RefreshTokens
                .Where(t => t.UserId == id && !t.IsRevoked)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true), ct);

            var appUser = await _userManager.FindByIdAsync(id.ToString());
            if (appUser is not null)
            {
                await _userManager.UpdateSecurityStampAsync(appUser);
                if (string.Equals(auditAction, "USER_BANNED", StringComparison.Ordinal))
                {
                    await _userManager.SetLockoutEndDateAsync(appUser, DateTimeOffset.MaxValue);
                }
            }
        }
        else
        {
            var appUser = await _userManager.FindByIdAsync(id.ToString());
            if (appUser is not null)
            {
                await _userManager.SetLockoutEndDateAsync(appUser, null);
            }
        }

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminId,
            Action = auditAction,
            Details = JsonSerializer.Serialize(new
            {
                targetUserId = id,
                isActive,
                correlationId = CorrelationContext.Current
            }, SnapshotOptions),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        _sessionValidator.InvalidateUser(id);

        _logger.LogInformation("User {TargetUser} {Action} by admin {AdminId}.", id, auditAction, adminId);
        return NoContent();
    }
}

