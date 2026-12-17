using CodeBac.Application.DTOs.Review;
using CodeBac.Infrastructure.Persistence;

namespace CodeBac.Infrastructure.ContentManagement;

public enum SoftDeleteResult
{
    NotFound,
    Deleted,
    AlreadyDeleted
}

public enum RestoreResult
{
    NotFound,
    Restored,
    AlreadyActive
}

/// <summary>
/// Contract for a content type managed by the admin governance &amp; review pipeline.
/// </summary>
public interface IContentTypeDescriptor
{
    /// <summary>Canonical singular content type identifier persisted in <c>CONTENT_REVISIONS.content_type</c>.</summary>
    string CanonicalType { get; }

    /// <summary>Additional route/query aliases that resolve to this descriptor (e.g. plural forms).</summary>
    IReadOnlyCollection<string> Aliases { get; }

    /// <summary>Validates a JSON snapshot for creation (<paramref name="isCreate"/> = true) or update.</summary>
    void ValidateSnapshot(string? snapshotJson, bool isCreate);

    /// <summary>
    /// Validates and stages a new live entity from <paramref name="snapshotJson"/> on <paramref name="db"/>
    /// without calling <c>SaveChangesAsync</c>, returning the newly assigned entity id.
    /// </summary>
    Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Validates and applies an update snapshot to an existing active entity on <paramref name="db"/>
    /// without calling <c>SaveChangesAsync</c>.
    /// </summary>
    Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Returns an <see cref="IQueryable{AdminContentItemDto}"/> over published and/or soft-deleted live rows.
    /// </summary>
    IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted);

    /// <summary>
    /// Extracts a human-readable display title from a revision JSON snapshot.
    /// </summary>
    string ExtractSnapshotTitle(string snapshotJson);

    /// <summary>
    /// Returns whether an active (non-soft-deleted, with active ancestors) live entity exists for <paramref name="entityId"/>.
    /// </summary>
    Task<bool> ExistsActiveAsync(
        CodeBacDbContext db,
        Guid entityId,
        CancellationToken ct = default);

    /// <summary>
    /// Soft-deletes the entity identified by <paramref name="entityId"/> if not already deleted.
    /// </summary>
    Task<SoftDeleteResult> SoftDeleteAsync(
        CodeBacDbContext db,
        Guid entityId,
        Guid deletedBy,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Restores a soft-deleted entity identified by <paramref name="entityId"/> if deleted.
    /// </summary>
    Task<RestoreResult> RestoreAsync(
        CodeBacDbContext db,
        Guid entityId,
        CancellationToken ct = default);

    /// <summary>
    /// Serializes the active live entity as a camelCase JSON snapshot for revision diff computation,
    /// or returns <c>null</c> if the entity is missing or inactive.
    /// </summary>
    Task<string?> GetPublishedSnapshotJsonAsync(
        CodeBacDbContext db,
        Guid entityId,
        CancellationToken ct = default);
}
