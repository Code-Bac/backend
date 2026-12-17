using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>summary</c> curriculum notes (<c>Lesson</c> or <c>Unit</c> scope).
/// </summary>
public sealed class SummaryDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "lessonId",
        "scope",
        "content"
    };

    public string CanonicalType => "summary";

    public IReadOnlyCollection<string> Aliases => ["summaries"];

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

        var summary = new Summary
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            Scope = SnapshotValidator.RequireEnum<SummaryScope>(fields, "scope"),
            Content = SnapshotValidator.RequireString(fields, "content"),
            CreatedAt = now
        };

        db.Summaries.Add(summary);
        return summary.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var summary = await db.Summaries
            .FirstOrDefaultAsync(s =>
                s.Id == entityId &&
                !s.IsDeleted &&
                !s.Lesson.IsDeleted &&
                !s.Lesson.Unit.IsDeleted &&
                !s.Lesson.Unit.Subject.IsDeleted, ct)
            ?? throw new NotFoundException("Summary", entityId);

        if (fields.ContainsKey("lessonId"))
        {
            var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
            await EnsureActiveLessonExistsAsync(db, lessonId, ct);
            summary.LessonId = lessonId;
        }

        if (fields.ContainsKey("scope"))
        {
            summary.Scope = SnapshotValidator.RequireEnum<SummaryScope>(fields, "scope");
        }

        if (fields.ContainsKey("content"))
        {
            summary.Content = SnapshotValidator.RequireString(fields, "content");
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Summaries, includePublished, includeDeleted)
            .Select(s => new AdminContentItemDto(
                s.Id,
                CanonicalType,
                s.Content.Length <= 120 ? s.Content : s.Content.Substring(0, 120),
                s.IsDeleted ? "deleted" : "published",
                s.IsDeleted,
                s.DeletedAt,
                s.DeletedBy,
                null,
                null,
                s.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "content", "scope");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Summaries.AsNoTracking()
            .AnyAsync(s => s.Id == entityId && !s.IsDeleted && !s.Lesson.IsDeleted && !s.Lesson.Unit.IsDeleted && !s.Lesson.Unit.Subject.IsDeleted, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Summaries, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Summaries, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Summaries.AsNoTracking()
            .Where(s => s.Id == entityId && !s.IsDeleted && !s.Lesson.IsDeleted && !s.Lesson.Unit.IsDeleted && !s.Lesson.Unit.Subject.IsDeleted)
            .Select(s => new
            {
                s.LessonId,
                Scope = s.Scope.ToString(),
                s.Content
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

        if (isCreate || fields.ContainsKey("scope"))
        {
            SnapshotValidator.RequireEnum<SummaryScope>(fields, "scope");
        }

        if (isCreate || fields.ContainsKey("content"))
        {
            SnapshotValidator.RequireString(fields, "content");
        }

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

