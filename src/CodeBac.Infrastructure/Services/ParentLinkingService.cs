using System.Data;
using System.Security.Cryptography;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Services;

public sealed class ParentLinkingService : IParentLinkingService
{
    private readonly CodeBacDbContext _db;

    public ParentLinkingService(CodeBacDbContext db)
    {
        _db = db;
    }

    public ParentLinkingCode CreateInitialCode(Guid studentId, DateTime now) =>
        new()
        {
            StudentId = studentId,
            Code = GenerateCode(),
            IsUsed = false,
            RevokedAt = null,
            ExpiresAt = null,
            CreatedAt = now
        };

    public async Task<LinkingCodeDto> GetOrCreateActiveCodeAsync(
        Guid studentId,
        DateTime now,
        CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('linking-code:' || {studentId}));", ct);

        var code = await _db.ParentLinkingCodes
            .AsNoTracking()
            .Where(c => c.StudentId == studentId
                        && !c.IsUsed
                        && c.RevokedAt == null
                        && (c.ExpiresAt == null || c.ExpiresAt > now))
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (code is null)
        {
            code = await IssueFreshCodeAsync(studentId, now, ct);
        }

        await tx.CommitAsync(ct);
        return ToDto(code);
    }

    public async Task<LinkingCodeDto> RegenerateCodeAsync(
        Guid studentId,
        DateTime now,
        CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('linking-code:' || {studentId}));", ct);

        var fresh = await IssueFreshCodeAsync(studentId, now, ct);
        await tx.CommitAsync(ct);

        return ToDto(fresh);
    }

    private async Task<ParentLinkingCode> IssueFreshCodeAsync(
        Guid studentId,
        DateTime now,
        CancellationToken ct)
    {
        // Revoke any active or expired-unrevoked rows so UX_PARENT_LINKING_CODES_active cannot collide.
        await _db.ParentLinkingCodes
            .Where(c => c.StudentId == studentId && !c.IsUsed && c.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.RevokedAt, now), ct);

        var fresh = CreateInitialCode(studentId, now);
        _db.ParentLinkingCodes.Add(fresh);
        await _db.SaveChangesAsync(ct);
        return fresh;
    }

    public Task<Guid> ClaimCodeForNewParentAsync(
        string linkingCode,
        DateTime now,
        CancellationToken ct = default) =>
        ValidateAndClaimCoreAsync(linkingCode, now, ct);

    public async Task<ParentStudentDto> LinkExistingParentAsync(
        Guid parentId,
        string linkingCode,
        DateTime now,
        CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var studentId = await ValidateAndClaimCoreAsync(linkingCode, now, ct);

            _db.ParentStudentRelationships.Add(new ParentStudentRelationship
            {
                ParentId = parentId,
                StudentId = studentId,
                CreatedAt = now
            });

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            var student = await _db.Users
                .AsNoTracking()
                .Include(u => u.StudentProfile)
                .SingleAsync(u => u.Id == studentId, ct);

            var currentStreak = await _db.Streaks
                .AsNoTracking()
                .Where(s => s.StudentId == studentId)
                .Select(s => (int?)s.CurrentStreak)
                .FirstOrDefaultAsync(ct) ?? 0;

            return new ParentStudentDto(
                studentId,
                student.FullName,
                student.StudentProfile?.TotalPoints ?? 0,
                currentStreak,
                now);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<Guid> ValidateAndClaimCoreAsync(
        string linkingCode,
        DateTime now,
        CancellationToken ct)
    {
        var normalized = linkingCode?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            throw new AppException(
                "Invalid, used, or revoked linking code.",
                ErrorCodes.InvalidLinkingCode,
                StatusCodes.Status400BadRequest);
        }

        var record = await _db.ParentLinkingCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Code == normalized, ct);

        if (record is null || !record.IsValidAt(now))
        {
            throw new AppException(
                "Invalid, used, or revoked linking code.",
                ErrorCodes.InvalidLinkingCode,
                StatusCodes.Status400BadRequest);
        }

        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('parent-link:' || {record.StudentId}));", ct);

        var alreadyLinked = await _db.ParentStudentRelationships
            .AsNoTracking()
            .AnyAsync(r => r.StudentId == record.StudentId, ct);

        if (alreadyLinked)
        {
            throw new ConflictException(
                "This student is already linked to a parent account.",
                ErrorCodes.Conflict);
        }

        var claimed = await _db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE ""PARENT_LINKING_CODES""
            SET is_used = true, used_at = {now}
            WHERE code = {normalized}
              AND is_used = false
              AND revoked_at IS NULL
              AND (expires_at IS NULL OR expires_at > {now});", ct);

        if (claimed == 0)
        {
            throw new AppException(
                "Invalid, used, or revoked linking code.",
                ErrorCodes.InvalidLinkingCode,
                StatusCodes.Status400BadRequest);
        }

        return record.StudentId;
    }

    private static LinkingCodeDto ToDto(ParentLinkingCode code) =>
        new(code.Code, code.CreatedAt, code.IsUsed, code.RevokedAt, code.ExpiresAt);

    private static string GenerateCode()
    {
        var bytes = new byte[6];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes)[..8].ToUpperInvariant().Replace("+", "A").Replace("/", "B");
    }
}
