using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.Infrastructure.Identity;

public sealed class UserSessionValidator : IUserSessionValidator
{
    private sealed record UserSessionSnapshot(bool Exists, bool IsActive, string? SecurityStamp);

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(15);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMemoryCache _cache;

    public UserSessionValidator(IServiceScopeFactory scopeFactory, IMemoryCache cache)
    {
        _scopeFactory = scopeFactory;
        _cache = cache;
    }

    public async Task<bool> IsSessionValidAsync(Guid userId, string? securityStampClaim, CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            return false;
        }

        var cacheKey = GetCacheKey(userId);
        if (!_cache.TryGetValue(cacheKey, out UserSessionSnapshot? snapshot) || snapshot is null)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

            var domainActive = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => (bool?)u.IsActive)
                .FirstOrDefaultAsync(ct);

            if (domainActive is null)
            {
                snapshot = new UserSessionSnapshot(false, false, null);
            }
            else
            {
                var stamp = await db.Set<AppUser>()
                    .AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => u.SecurityStamp)
                    .FirstOrDefaultAsync(ct);

                snapshot = new UserSessionSnapshot(true, domainActive.Value, stamp);
            }

            _cache.Set(cacheKey, snapshot, CacheTtl);
        }

        if (!snapshot.Exists || !snapshot.IsActive)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(snapshot.SecurityStamp) &&
            !string.Equals(securityStampClaim, snapshot.SecurityStamp, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    public void InvalidateUser(Guid userId)
    {
        if (userId != Guid.Empty)
        {
            _cache.Remove(GetCacheKey(userId));
        }
    }

    private static string GetCacheKey(Guid userId) => $"session_state:{userId:N}";
}

