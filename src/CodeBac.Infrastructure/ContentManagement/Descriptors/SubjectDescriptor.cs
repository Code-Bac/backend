using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>subject</c> curriculum items.
/// </summary>
public sealed class SubjectDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "titleAr",
        "titleEn",
        "description"
    };

    public string CanonicalType => "subject";

    public IReadOnlyCollection<string> Aliases => ["subjects"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: true);

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = SnapshotValidator.RequireString(fields, "titleAr"),
            TitleEn = SnapshotValidator.RequireString(fields, "titleEn"),
            Description = SnapshotValidator.GetOptionalString(fields, "description", allowWhitespace: true),
            CreatedAt = now
        };

        db.Subjects.Add(subject);
        return await Task.FromResult(subject.Id);
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var subject = await db.Subjects
            .FirstOrDefaultAsync(s => s.Id == entityId && !s.IsDeleted, ct)
            ?? throw new NotFoundException("Subject", entityId);

        if (fields.ContainsKey("titleAr"))
        {
            subject.TitleAr = SnapshotValidator.RequireString(fields, "titleAr");
        }

        if (fields.ContainsKey("titleEn"))
        {
            subject.TitleEn = SnapshotValidator.RequireString(fields, "titleEn");
        }

        if (fields.ContainsKey("description"))
        {
            subject.Description = SnapshotValidator.GetOptionalString(fields, "description", allowWhitespace: true);
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Subjects, includePublished, includeDeleted)
            .Select(s => new AdminContentItemDto(
                s.Id,
                CanonicalType,
                s.TitleEn,
                s.IsDeleted ? "deleted" : "published",
                s.IsDeleted,
                s.DeletedAt,
                s.DeletedBy,
                null,
                null,
                s.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "titleEn", "titleAr");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Subjects.AsNoTracking().AnyAsync(s => s.Id == entityId && !s.IsDeleted, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Subjects, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Subjects, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Subjects.AsNoTracking()
            .Where(s => s.Id == entityId && !s.IsDeleted)
            .Select(s => new
            {
                s.TitleAr,
                s.TitleEn,
                s.Description
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static Dictionary<string, JsonElement> ValidateAndParse(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("titleAr"))
        {
            SnapshotValidator.RequireString(fields, "titleAr");
        }

        if (isCreate || fields.ContainsKey("titleEn"))
        {
            SnapshotValidator.RequireString(fields, "titleEn");
        }

        SnapshotValidator.GetOptionalString(fields, "description", allowWhitespace: true);
        return fields;
    }
}

