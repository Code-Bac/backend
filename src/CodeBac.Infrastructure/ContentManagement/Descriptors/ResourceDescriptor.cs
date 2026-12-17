using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>resource</c> learning materials attached to a lesson.
/// </summary>
public sealed class ResourceDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "lessonId",
        "resourceType",
        "url",
        "title"
    };

    public string CanonicalType => "resource";

    public IReadOnlyCollection<string> Aliases =>
        ["resources", "learning-resource", "learning-resources"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: true);

        var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
        await EnsureActiveLessonExistsAsync(db, lessonId, ct);

        var resource = new LearningResource
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            ResourceType = SnapshotValidator.RequireString(fields, "resourceType"),
            Url = SnapshotValidator.RequireAbsoluteHttpUrl(fields, "url"),
            Title = SnapshotValidator.GetOptionalString(fields, "title", allowWhitespace: true),
            CreatedAt = now
        };

        db.LearningResources.Add(resource);
        return resource.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var resource = await db.LearningResources
            .FirstOrDefaultAsync(r =>
                r.Id == entityId &&
                !r.IsDeleted &&
                !r.Lesson.IsDeleted &&
                !r.Lesson.Unit.IsDeleted &&
                !r.Lesson.Unit.Subject.IsDeleted, ct)
            ?? throw new NotFoundException("LearningResource", entityId);

        if (fields.ContainsKey("lessonId"))
        {
            var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
            await EnsureActiveLessonExistsAsync(db, lessonId, ct);
            resource.LessonId = lessonId;
        }

        if (fields.ContainsKey("resourceType"))
        {
            resource.ResourceType = SnapshotValidator.RequireString(fields, "resourceType");
        }

        if (fields.ContainsKey("url"))
        {
            resource.Url = SnapshotValidator.RequireAbsoluteHttpUrl(fields, "url");
        }

        if (fields.ContainsKey("title"))
        {
            resource.Title = SnapshotValidator.GetOptionalString(fields, "title", allowWhitespace: true);
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.LearningResources, includePublished, includeDeleted)
            .Select(r => new AdminContentItemDto(
                r.Id,
                CanonicalType,
                string.IsNullOrWhiteSpace(r.Title) ? r.Url : r.Title,
                r.IsDeleted ? "deleted" : "published",
                r.IsDeleted,
                r.DeletedAt,
                r.DeletedBy,
                null,
                null,
                r.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "title", "url", "resourceType");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.LearningResources.AsNoTracking()
            .AnyAsync(r => r.Id == entityId && !r.IsDeleted && !r.Lesson.IsDeleted && !r.Lesson.Unit.IsDeleted && !r.Lesson.Unit.Subject.IsDeleted, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.LearningResources, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.LearningResources, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.LearningResources.AsNoTracking()
            .Where(r => r.Id == entityId && !r.IsDeleted && !r.Lesson.IsDeleted && !r.Lesson.Unit.IsDeleted && !r.Lesson.Unit.Subject.IsDeleted)
            .Select(r => new
            {
                r.LessonId,
                r.ResourceType,
                r.Url,
                r.Title
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static Dictionary<string, JsonElement> ValidateAndParse(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("lessonId"))
        {
            SnapshotValidator.RequireGuid(fields, "lessonId");
        }

        if (isCreate || fields.ContainsKey("resourceType"))
        {
            SnapshotValidator.RequireString(fields, "resourceType");
        }

        if (isCreate || fields.ContainsKey("url"))
        {
            SnapshotValidator.RequireAbsoluteHttpUrl(fields, "url");
        }

        SnapshotValidator.GetOptionalString(fields, "title", allowWhitespace: true);
        return fields;
    }

    private static async Task EnsureActiveLessonExistsAsync(CodeBacDbContext db, Guid lessonId, CancellationToken ct)
    {
        var exists = await db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
        if (!exists)
        {
            throw new NotFoundException("Lesson", lessonId);
        }
    }
}

