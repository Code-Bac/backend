using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>lesson</c> curriculum items.
/// </summary>
public sealed class LessonDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "unitId",
        "titleAr",
        "titleEn",
        "content",
        "textbookReference",
        "aiLessonKey",
        "estimatedDuration",
        "orderIndex"
    };

    public string CanonicalType => "lesson";

    public IReadOnlyCollection<string> Aliases => ["lessons"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate)
        {
            SnapshotValidator.RequireGuid(fields, "unitId");
            SnapshotValidator.RequireString(fields, "titleAr");
            SnapshotValidator.RequireString(fields, "titleEn");
        }
        else
        {
            if (fields.ContainsKey("unitId"))
            {
                SnapshotValidator.RequireGuid(fields, "unitId");
            }
            if (fields.ContainsKey("titleAr"))
            {
                SnapshotValidator.RequireString(fields, "titleAr");
            }
            if (fields.ContainsKey("titleEn"))
            {
                SnapshotValidator.RequireString(fields, "titleEn");
            }
        }

        SnapshotValidator.GetOptionalString(fields, "content", allowWhitespace: true);
        SnapshotValidator.GetOptionalString(fields, "textbookReference", maxLength: 200, allowWhitespace: true);
        SnapshotValidator.GetOptionalString(fields, "aiLessonKey", maxLength: 200, allowWhitespace: true);
        SnapshotValidator.GetOptionalInt(fields, "estimatedDuration", min: 1);
        if (fields.ContainsKey("orderIndex"))
        {
            SnapshotValidator.RequireInt(fields, "orderIndex", min: 0);
        }
    }

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        ValidateSnapshot(snapshotJson, isCreate: true);
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        var unitId = SnapshotValidator.RequireGuid(fields, "unitId");
        var unitExists = await db.Units.WhereActive().AnyAsync(u => u.Id == unitId, ct);
        if (!unitExists)
        {
            throw new NotFoundException("Unit", unitId);
        }

        var nextOrder = SnapshotValidator.GetOptionalInt(fields, "orderIndex", min: 0)
            ?? ((await db.Lessons.Where(l => l.UnitId == unitId).MaxAsync(l => (int?)l.OrderIndex, ct)) ?? 0) + 1;

        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unitId,
            TitleAr = SnapshotValidator.RequireString(fields, "titleAr"),
            TitleEn = SnapshotValidator.RequireString(fields, "titleEn"),
            Content = SnapshotValidator.GetOptionalString(fields, "content", allowWhitespace: true),
            TextbookReference = SnapshotValidator.GetOptionalString(fields, "textbookReference", maxLength: 200, allowWhitespace: true),
            AiLessonKey = NormalizeOptionalKey(SnapshotValidator.GetOptionalString(fields, "aiLessonKey", maxLength: 200, allowWhitespace: true)),
            EstimatedDuration = SnapshotValidator.GetOptionalInt(fields, "estimatedDuration", min: 1),
            OrderIndex = nextOrder,
            UpdatedAt = now,
            CreatedAt = now
        };

        db.Lessons.Add(lesson);
        return lesson.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        ValidateSnapshot(snapshotJson, isCreate: false);
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        var lesson = await db.Lessons.WhereActive().FirstOrDefaultAsync(l => l.Id == entityId, ct)
                     ?? throw new NotFoundException("Lesson", entityId);

        if (fields.ContainsKey("unitId"))
        {
            var unitId = SnapshotValidator.RequireGuid(fields, "unitId");
            var unitExists = await db.Units.WhereActive().AnyAsync(u => u.Id == unitId, ct);
            if (!unitExists)
            {
                throw new NotFoundException("Unit", unitId);
            }
            lesson.UnitId = unitId;
        }

        if (fields.ContainsKey("titleAr"))
        {
            lesson.TitleAr = SnapshotValidator.RequireString(fields, "titleAr");
        }

        if (fields.ContainsKey("titleEn"))
        {
            lesson.TitleEn = SnapshotValidator.RequireString(fields, "titleEn");
        }

        if (fields.ContainsKey("content"))
        {
            lesson.Content = SnapshotValidator.GetOptionalString(fields, "content", allowWhitespace: true);
        }

        if (fields.ContainsKey("textbookReference"))
        {
            lesson.TextbookReference = SnapshotValidator.GetOptionalString(fields, "textbookReference", maxLength: 200, allowWhitespace: true);
        }

        if (fields.ContainsKey("aiLessonKey"))
        {
            lesson.AiLessonKey = NormalizeOptionalKey(SnapshotValidator.GetOptionalString(fields, "aiLessonKey", maxLength: 200, allowWhitespace: true));
        }

        if (fields.ContainsKey("estimatedDuration"))
        {
            lesson.EstimatedDuration = SnapshotValidator.GetOptionalInt(fields, "estimatedDuration", min: 1);
        }

        if (fields.ContainsKey("orderIndex"))
        {
            lesson.OrderIndex = SnapshotValidator.RequireInt(fields, "orderIndex", min: 0);
        }

        lesson.UpdatedAt = now;
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Lessons, includePublished, includeDeleted)
            .Select(l => new AdminContentItemDto(
                l.Id,
                CanonicalType,
                l.TitleEn,
                l.IsDeleted ? "deleted" : "published",
                l.IsDeleted,
                l.DeletedAt,
                l.DeletedBy,
                null,
                null,
                l.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "titleEn", "titleAr");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Lessons.AsNoTracking().WhereActive().AnyAsync(l => l.Id == entityId, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Lessons, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Lessons, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Lessons.AsNoTracking()
            .WhereActive()
            .Where(l => l.Id == entityId)
            .Select(l => new
            {
                l.UnitId,
                l.TitleAr,
                l.TitleEn,
                l.Content,
                l.TextbookReference,
                l.AiLessonKey,
                l.EstimatedDuration,
                l.OrderIndex
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static string? NormalizeOptionalKey(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
