using System.Text.Json;
using CodeBac.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Shared query, soft-delete, restore, and snapshot-title helpers for admin content governance descriptors.
/// </summary>
internal static class SoftDeletableDescriptorHelper
{
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    public static string SerializeSnapshot<T>(T value) =>
        JsonSerializer.Serialize(value, SnapshotOptions);

    public static IQueryable<TEntity> FilterLive<TEntity>(
        IQueryable<TEntity> source,
        bool includePublished,
        bool includeDeleted)
        where TEntity : SoftDeletableEntity
    {
        var query = source.IgnoreQueryFilters().AsNoTracking();

        if (!includePublished && !includeDeleted)
        {
            return query.Where(_ => false);
        }

        if (!includePublished && includeDeleted)
        {
            return query.Where(x => x.IsDeleted)
                .OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.Id);
        }

        if (includePublished && !includeDeleted)
        {
            return query.Where(x => !x.IsDeleted)
                .OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.Id);
        }

        return query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id);
    }

    public static async Task<SoftDeleteResult> SoftDeleteAsync<TEntity>(
        DbSet<TEntity> set,
        Guid entityId,
        Guid deletedBy,
        DateTime now,
        CancellationToken ct = default)
        where TEntity : SoftDeletableEntity
    {
        var entity = await set
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(e => e.Id == entityId, ct);

        if (entity is null)
        {
            return SoftDeleteResult.NotFound;
        }

        if (entity.IsDeleted)
        {
            return SoftDeleteResult.AlreadyDeleted;
        }

        entity.IsDeleted = true;
        entity.DeletedAt = now;
        entity.DeletedBy = deletedBy;
        return SoftDeleteResult.Deleted;
    }

    public static async Task<RestoreResult> RestoreAsync<TEntity>(
        DbSet<TEntity> set,
        Guid entityId,
        CancellationToken ct = default)
        where TEntity : SoftDeletableEntity
    {
        var entity = await set
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(e => e.Id == entityId, ct);

        if (entity is null)
        {
            return RestoreResult.NotFound;
        }

        if (!entity.IsDeleted)
        {
            return RestoreResult.AlreadyActive;
        }

        entity.IsDeleted = false;
        entity.DeletedAt = null;
        entity.DeletedBy = null;
        return RestoreResult.Restored;
    }

    public static string ExtractTitleFromJson(string snapshotJson, params string[] candidateKeys)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            return "(untitled)";
        }

        try
        {
            using var doc = JsonDocument.Parse(snapshotJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return "(untitled)";
            }

            foreach (var key in candidateKeys)
            {
                if (doc.RootElement.TryGetProperty(key, out var prop) &&
                    prop.ValueKind == JsonValueKind.String)
                {
                    var val = prop.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        return val.Length <= 120 ? val : val[..120];
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Fall through to default title
        }

        return "(untitled)";
    }
}

