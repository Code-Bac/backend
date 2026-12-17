using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>unit</c> curriculum items.
/// </summary>
public sealed class UnitDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "subjectId",
        "titleAr",
        "titleEn",
        "description",
        "orderIndex"
    };

    public string CanonicalType => "unit";

    public IReadOnlyCollection<string> Aliases => ["units"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: true);

        var subjectId = SnapshotValidator.RequireGuid(fields, "subjectId");
        var subjectExists = await db.Subjects.AnyAsync(s => s.Id == subjectId && !s.IsDeleted, ct);
        if (!subjectExists)
        {
            throw new NotFoundException("Subject", subjectId);
        }

        var nextOrder = SnapshotValidator.GetOptionalInt(fields, "orderIndex", min: 0)
            ?? ((await db.Units.Where(u => u.SubjectId == subjectId).MaxAsync(u => (int?)u.OrderIndex, ct)) ?? 0) + 1;

        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subjectId,
            TitleAr = SnapshotValidator.RequireString(fields, "titleAr"),
            TitleEn = SnapshotValidator.RequireString(fields, "titleEn"),
            Description = SnapshotValidator.GetOptionalString(fields, "description", allowWhitespace: true),
            OrderIndex = nextOrder,
            CreatedAt = now
        };

        db.Units.Add(unit);
        return unit.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var unit = await db.Units.WhereActive().FirstOrDefaultAsync(u => u.Id == entityId, ct)
                   ?? throw new NotFoundException("Unit", entityId);

        if (fields.ContainsKey("subjectId"))
        {
            var subjectId = SnapshotValidator.RequireGuid(fields, "subjectId");
            var subjectExists = await db.Subjects.AnyAsync(s => s.Id == subjectId && !s.IsDeleted, ct);
            if (!subjectExists)
            {
                throw new NotFoundException("Subject", subjectId);
            }
            unit.SubjectId = subjectId;
        }

        if (fields.ContainsKey("titleAr"))
        {
            unit.TitleAr = SnapshotValidator.RequireString(fields, "titleAr");
        }

        if (fields.ContainsKey("titleEn"))
        {
            unit.TitleEn = SnapshotValidator.RequireString(fields, "titleEn");
        }

        if (fields.ContainsKey("description"))
        {
            unit.Description = SnapshotValidator.GetOptionalString(fields, "description", allowWhitespace: true);
        }

        if (fields.ContainsKey("orderIndex"))
        {
            unit.OrderIndex = SnapshotValidator.RequireInt(fields, "orderIndex", min: 0);
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Units, includePublished, includeDeleted)
            .Select(u => new AdminContentItemDto(
                u.Id,
                CanonicalType,
                u.TitleEn,
                u.IsDeleted ? "deleted" : "published",
                u.IsDeleted,
                u.DeletedAt,
                u.DeletedBy,
                null,
                null,
                u.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "titleEn", "titleAr");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Units.AsNoTracking().WhereActive().AnyAsync(u => u.Id == entityId, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Units, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Units, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Units.AsNoTracking()
            .WhereActive()
            .Where(u => u.Id == entityId)
            .Select(u => new
            {
                u.SubjectId,
                u.TitleAr,
                u.TitleEn,
                u.Description,
                u.OrderIndex
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static Dictionary<string, JsonElement> ValidateAndParse(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("subjectId"))
        {
            SnapshotValidator.RequireGuid(fields, "subjectId");
        }

        if (isCreate || fields.ContainsKey("titleAr"))
        {
            SnapshotValidator.RequireString(fields, "titleAr");
        }

        if (isCreate || fields.ContainsKey("titleEn"))
        {
            SnapshotValidator.RequireString(fields, "titleEn");
        }

        SnapshotValidator.GetOptionalString(fields, "description", allowWhitespace: true);

        if (fields.ContainsKey("orderIndex"))
        {
            SnapshotValidator.RequireInt(fields, "orderIndex", min: 0);
        }

        return fields;
    }
}

