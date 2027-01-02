using System.Collections.Concurrent;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.Services;

public sealed class IdempotencyService : IIdempotencyService
{
    private const int InProgressStatusCode = 0;
    private const int MaxCachedResponseBytes = 128 * 1024;
    private static readonly TimeSpan InProgressLeaseTimeout = TimeSpan.FromMinutes(3);

    private sealed class SemaphoreEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount;
    }

    private readonly ConcurrentDictionary<string, SemaphoreEntry> _keyLocks = new(StringComparer.Ordinal);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<IdempotencyOptions> _options;
    private readonly TimeProvider _timeProvider;

    public IdempotencyService(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<IdempotencyOptions> options,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<IdempotencyExecutionResult> ExecuteAsync<T>(
        string scope,
        string? idempotencyKey,
        object? requestPayload,
        int successStatusCode,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        if (idempotencyKey is null)
        {
            var fresh = await action(ct);
            var freshJson = JsonSerializer.Serialize(fresh, CodeBacJsonOptions.Default);
            return new IdempotencyExecutionResult(successStatusCode, freshJson, WasReplayed: false);
        }

        var normalizedKey = ValidateKey(idempotencyKey);
        var requestHash = ComputeRequestHash(requestPayload);
        var lockKey = $"{scope}\0{normalizedKey}";

        var entry = AcquireEntry(lockKey);
        try
        {
            await entry.Semaphore.WaitAsync(ct);
            try
            {
                // Phase 1: Short transaction to check replay or reserve an InProgress placeholder.
                // Never hold a DB connection/transaction open across external HTTP/LLM/runner I/O.
                var existing = await TryClaimOrReplayAsync(scope, normalizedKey, requestHash, ct);
                if (existing is not null)
                {
                    return existing;
                }

                // Phase 2: Execute the caller's action without holding an open DB transaction.
                T result;
                try
                {
                    result = await action(ct);
                }
                catch
                {
                    await ReleaseInProgressAsync(scope, normalizedKey);
                    throw;
                }

                var responseBody = JsonSerializer.Serialize(result, CodeBacJsonOptions.Default);

                // Phase 3: Short transaction to persist the completed response (or release if oversized).
                if (Encoding.UTF8.GetByteCount(responseBody) <= MaxCachedResponseBytes)
                {
                    await FinalizeRecordAsync(scope, normalizedKey, successStatusCode, responseBody);
                }
                else
                {
                    await ReleaseInProgressAsync(scope, normalizedKey);
                }

                return new IdempotencyExecutionResult(successStatusCode, responseBody, WasReplayed: false);
            }
            finally
            {
                entry.Semaphore.Release();
            }
        }
        finally
        {
            ReleaseEntry(lockKey, entry);
        }
    }

    private async Task<IdempotencyExecutionResult?> TryClaimOrReplayAsync(
        string scope,
        string normalizedKey,
        string requestHash,
        CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var retentionHours = Math.Max(1, _options.CurrentValue.RetentionHours);
        var cutoff = now - TimeSpan.FromHours(retentionHours);
        var staleInProgressCutoff = now - InProgressLeaseTimeout;

        await using var dbScope = _scopeFactory.CreateAsyncScope();
        var db = dbScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await db.AcquireAdvisoryLockAsync($"idem:{scope}:{normalizedKey}", ct);

        var existing = await db.IdempotencyRecords
            .FirstOrDefaultAsync(r => r.Scope == scope && r.Key == normalizedKey, ct);

        if (existing is not null)
        {
            var isExpired = existing.StatusCode != InProgressStatusCode && existing.CreatedAt < cutoff;
            var isStaleInProgress = existing.StatusCode == InProgressStatusCode && existing.CreatedAt < staleInProgressCutoff;

            if (isExpired || isStaleInProgress)
            {
                db.IdempotencyRecords.Remove(existing);
                await db.SaveChangesAsync(ct);
            }
            else if (existing.StatusCode == InProgressStatusCode)
            {
                throw new ConflictException(
                    "A request with this Idempotency-Key is currently in progress. Please retry shortly.",
                    ErrorCodes.Conflict);
            }
            else
            {
                if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
                {
                    throw new ConflictException(
                        "The Idempotency-Key was already used with a different request payload.",
                        ErrorCodes.IdempotencyKeyReused);
                }

                await tx.CommitAsync(ct);
                return new IdempotencyExecutionResult(existing.StatusCode, existing.ResponseBody, WasReplayed: true);
            }
        }

        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Scope = scope,
            Key = normalizedKey,
            RequestHash = requestHash,
            StatusCode = InProgressStatusCode,
            ResponseBody = string.Empty,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }

    private async Task FinalizeRecordAsync(
        string scope,
        string normalizedKey,
        int statusCode,
        string responseBody)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await using var dbScope = _scopeFactory.CreateAsyncScope();
        var db = dbScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        await db.IdempotencyRecords
            .Where(r => r.Scope == scope && r.Key == normalizedKey && r.StatusCode == InProgressStatusCode)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.StatusCode, statusCode)
                .SetProperty(r => r.ResponseBody, responseBody)
                .SetProperty(r => r.CreatedAt, now), CancellationToken.None);
    }

    private async Task ReleaseInProgressAsync(string scope, string normalizedKey)
    {
        try
        {
            await using var dbScope = _scopeFactory.CreateAsyncScope();
            var db = dbScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

            await db.IdempotencyRecords
                .Where(r => r.Scope == scope && r.Key == normalizedKey && r.StatusCode == InProgressStatusCode)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch
        {
            // Stale InProgress records are also recovered automatically after InProgressLeaseTimeout.
        }
    }

    public async Task<int> CleanupExpiredAsync(CancellationToken ct = default)
    {
        var retentionHours = Math.Max(1, _options.CurrentValue.RetentionHours);
        var cutoff = _timeProvider.GetUtcNow().UtcDateTime - TimeSpan.FromHours(retentionHours);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        return await db.IdempotencyRecords
            .Where(r => r.CreatedAt < cutoff)
            .ExecuteDeleteAsync(ct);
    }

    private string ValidateKey(string rawKey)
    {
        var maxLen = Math.Clamp(_options.CurrentValue.MaxKeyLength, 16, 128);
        var trimmed = rawKey.Trim();

        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > maxLen || trimmed.Any(c => c < 0x20 || c > 0x7E))
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["idempotencyKey"] = [$"Idempotency-Key must be a non-empty printable ASCII string of at most {maxLen} characters."]
                });
        }

        return trimmed;
    }

    private static string ComputeRequestHash(object? payload)
    {
        var canonical = payload is null
            ? string.Empty
            : JsonSerializer.Serialize(payload, CodeBacJsonOptions.Default);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(bytes);
    }

    private SemaphoreEntry AcquireEntry(string key)
    {
        while (true)
        {
            var entry = _keyLocks.GetOrAdd(key, static _ => new SemaphoreEntry());
            lock (entry)
            {
                if (_keyLocks.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                {
                    entry.RefCount++;
                    return entry;
                }
            }
        }
    }

    private void ReleaseEntry(string key, SemaphoreEntry entry)
    {
        lock (entry)
        {
            entry.RefCount--;
            if (entry.RefCount == 0)
            {
                _keyLocks.TryRemove(new KeyValuePair<string, SemaphoreEntry>(key, entry));
            }
        }
    }
}
