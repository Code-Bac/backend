using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>glossary</c> terms, maintaining normalized Arabic columns and lesson links.
/// </summary>
public sealed class GlossaryDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "termAr",
        "termEn",
        "definitionAr",
        "definitionEn",
        "lessonIds"
    };

    public string CanonicalType => "glossary";

    public IReadOnlyCollection<string> Aliases =>
        ["glossary-term", "glossary-terms", "glossary_term", "glossary_terms"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: true);

        var termAr = SnapshotValidator.RequireString(fields, "termAr");
        var definitionAr = SnapshotValidator.RequireString(fields, "definitionAr");
        var lessonIds = SnapshotValidator.GetOptionalDistinctGuidList(fields, "lessonIds", allowEmpty: true);

        if (lessonIds is { Count: > 0 })
        {
            await EnsureActiveLessonsExistAsync(db, lessonIds, ct);
        }

        var term = new GlossaryTerm
        {
            Id = Guid.NewGuid(),
            TermAr = termAr,
            TermEn = SnapshotValidator.RequireString(fields, "termEn"),
            DefinitionAr = definitionAr,
            DefinitionEn = SnapshotValidator.RequireString(fields, "definitionEn"),
            TermArNormalized = ArabicTextNormalizer.Normalize(termAr),
            DefinitionArNormalized = ArabicTextNormalizer.Normalize(definitionAr),
            CreatedAt = now
        };

        db.GlossaryTerms.Add(term);

        if (lessonIds is { Count: > 0 })
        {
            foreach (var lessonId in lessonIds)
            {
                db.LessonGlossaryTerms.Add(new LessonGlossaryTerm
                {
                    LessonId = lessonId,
                    TermId = term.Id
                });
            }
        }

        return term.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var term = await db.GlossaryTerms
            .Include(t => t.LessonTerms)
            .FirstOrDefaultAsync(t => t.Id == entityId && !t.IsDeleted, ct)
            ?? throw new NotFoundException("GlossaryTerm", entityId);

        if (fields.ContainsKey("termAr"))
        {
            term.TermAr = SnapshotValidator.RequireString(fields, "termAr");
            term.TermArNormalized = ArabicTextNormalizer.Normalize(term.TermAr);
        }

        if (fields.ContainsKey("termEn"))
        {
            term.TermEn = SnapshotValidator.RequireString(fields, "termEn");
        }

        if (fields.ContainsKey("definitionAr"))
        {
            term.DefinitionAr = SnapshotValidator.RequireString(fields, "definitionAr");
            term.DefinitionArNormalized = ArabicTextNormalizer.Normalize(term.DefinitionAr);
        }

        if (fields.ContainsKey("definitionEn"))
        {
            term.DefinitionEn = SnapshotValidator.RequireString(fields, "definitionEn");
        }

        if (fields.ContainsKey("lessonIds"))
        {
            var desiredIds = SnapshotValidator.RequireDistinctGuidList(fields, "lessonIds", allowEmpty: true);
            await EnsureActiveLessonsExistAsync(db, desiredIds, ct);

            var desiredSet = desiredIds.ToHashSet();
            var toRemove = term.LessonTerms.Where(lt => !desiredSet.Contains(lt.LessonId)).ToList();
            if (toRemove.Count > 0)
            {
                db.LessonGlossaryTerms.RemoveRange(toRemove);
            }

            var existingSet = term.LessonTerms.Select(lt => lt.LessonId).ToHashSet();
            foreach (var lessonId in desiredIds)
            {
                if (!existingSet.Contains(lessonId))
                {
                    db.LessonGlossaryTerms.Add(new LessonGlossaryTerm
                    {
                        LessonId = lessonId,
                        TermId = term.Id
                    });
                }
            }
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.GlossaryTerms, includePublished, includeDeleted)
            .Select(g => new AdminContentItemDto(
                g.Id,
                CanonicalType,
                g.TermEn,
                g.IsDeleted ? "deleted" : "published",
                g.IsDeleted,
                g.DeletedAt,
                g.DeletedBy,
                null,
                null,
                g.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "termEn", "termAr");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.GlossaryTerms.AsNoTracking().AnyAsync(g => g.Id == entityId && !g.IsDeleted, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.GlossaryTerms, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.GlossaryTerms, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.GlossaryTerms.AsNoTracking()
            .Where(g => g.Id == entityId && !g.IsDeleted)
            .Select(g => new
            {
                g.TermAr,
                g.TermEn,
                g.DefinitionAr,
                g.DefinitionEn,
                LessonIds = g.LessonTerms
                    .OrderBy(lt => lt.LessonId)
                    .Select(lt => lt.LessonId)
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static Dictionary<string, JsonElement> ValidateAndParse(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("termAr"))
        {
            SnapshotValidator.RequireString(fields, "termAr");
        }

        if (isCreate || fields.ContainsKey("termEn"))
        {
            SnapshotValidator.RequireString(fields, "termEn");
        }

        if (isCreate || fields.ContainsKey("definitionAr"))
        {
            SnapshotValidator.RequireString(fields, "definitionAr");
        }

        if (isCreate || fields.ContainsKey("definitionEn"))
        {
            SnapshotValidator.RequireString(fields, "definitionEn");
        }

        if (fields.ContainsKey("lessonIds"))
        {
            SnapshotValidator.RequireDistinctGuidList(fields, "lessonIds", allowEmpty: true);
        }

        return fields;
    }

    private static async Task EnsureActiveLessonsExistAsync(
        CodeBacDbContext db,
        IReadOnlyList<Guid> lessonIds,
        CancellationToken ct)
    {
        if (lessonIds.Count == 0)
        {
            return;
        }

        var foundIds = await db.Lessons
            .AsNoTracking()
            .WhereActive()
            .Where(l => lessonIds.Contains(l.Id))
            .Select(l => l.Id)
            .ToListAsync(ct);

        if (foundIds.Count != lessonIds.Count)
        {
            var foundSet = foundIds.ToHashSet();
            var missing = lessonIds.First(id => !foundSet.Contains(id));
            throw new NotFoundException("Lesson", missing);
        }
    }
}

