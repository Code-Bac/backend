using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Search;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Queries active curriculum lessons, glossary terms, and exercises in one categorised search response.
/// </summary>
public sealed class SearchService : ISearchService
{
    public const int MaxLimit = 50;
    public const int MaxQueryLength = 200;
    private const int MaxSnippetLength = 160;

    private readonly CodeBacDbContext _db;

    public SearchService(CodeBacDbContext db)
    {
        _db = db;
    }

    public async Task<SearchResultDto> SearchAsync(
        string? query,
        int limit = ISearchService.DefaultLimit,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new AppException("Search query is required.", ErrorCodes.ValidationError, 400);
        }

        var trimmed = query.Trim();
        if (trimmed.Length > MaxQueryLength)
        {
            throw new AppException(
                $"Search query must not exceed {MaxQueryLength} characters.",
                ErrorCodes.ValidationError,
                400);
        }

        if (limit is < 1 or > MaxLimit)
        {
            throw new AppException(
                $"Limit must be between 1 and {MaxLimit}.",
                ErrorCodes.ValidationError,
                400);
        }

        var rawPattern = $"%{LikePatternHelper.Escape(trimmed)}%";
        var normalized = ArabicTextNormalizer.Normalize(trimmed);
        var hasNormalized = normalized.Length > 0;
        var normalizedPattern = hasNormalized ? $"%{LikePatternHelper.Escape(normalized)}%" : string.Empty;

        var lessonsQuery = _db.Lessons
            .AsNoTracking()
            .WhereActive();

        lessonsQuery = hasNormalized && !string.Equals(normalized, trimmed, StringComparison.OrdinalIgnoreCase)
            ? lessonsQuery.Where(l =>
                EF.Functions.ILike(l.TitleAr, rawPattern, "\\") ||
                EF.Functions.ILike(l.TitleAr, normalizedPattern, "\\") ||
                EF.Functions.ILike(l.TitleEn, rawPattern, "\\") ||
                (l.Content != null && EF.Functions.ILike(l.Content, rawPattern, "\\")))
            : lessonsQuery.Where(l =>
                EF.Functions.ILike(l.TitleAr, rawPattern, "\\") ||
                EF.Functions.ILike(l.TitleEn, rawPattern, "\\") ||
                (l.Content != null && EF.Functions.ILike(l.Content, rawPattern, "\\")));

        var rawLessons = await lessonsQuery
            .OrderBy(l => l.Unit.OrderIndex)
            .ThenBy(l => l.OrderIndex)
            .ThenBy(l => l.Id)
            .Take(limit)
            .Select(l => new
            {
                l.Id,
                l.UnitId,
                l.Unit.SubjectId,
                l.TitleAr,
                l.TitleEn,
                l.Content
            })
            .ToListAsync(ct);

        var lessons = rawLessons
            .Select(l => new SearchLessonHitDto(
                l.Id,
                l.UnitId,
                l.SubjectId,
                l.TitleAr,
                l.TitleEn,
                BuildSnippet(l.Content)))
            .ToList();

        var glossaryQuery = _db.GlossaryTerms
            .AsNoTracking()
            .Where(t => !t.IsDeleted);

        glossaryQuery = hasNormalized
            ? glossaryQuery.Where(t =>
                EF.Functions.ILike(t.TermArNormalized, normalizedPattern, "\\") ||
                EF.Functions.ILike(t.DefinitionArNormalized, normalizedPattern, "\\") ||
                EF.Functions.ILike(t.TermEn, rawPattern, "\\") ||
                EF.Functions.ILike(t.DefinitionEn, rawPattern, "\\"))
            : glossaryQuery.Where(t =>
                EF.Functions.ILike(t.TermEn, rawPattern, "\\") ||
                EF.Functions.ILike(t.DefinitionEn, rawPattern, "\\"));

        var glossary = await glossaryQuery
            .OrderBy(t => t.TermEn)
            .ThenBy(t => t.Id)
            .Take(limit)
            .Select(t => new SearchGlossaryHitDto(
                t.Id,
                t.TermAr,
                t.TermEn,
                t.DefinitionAr,
                t.DefinitionEn))
            .ToListAsync(ct);

        var exercises = await _db.Exercises
            .AsNoTracking()
            .WhereActive()
            .Where(e =>
                EF.Functions.ILike(e.Title, rawPattern, "\\") ||
                EF.Functions.ILike(e.Description, rawPattern, "\\"))
            .OrderBy(e => e.OrderIndex)
            .ThenBy(e => e.Id)
            .Take(limit)
            .Select(e => new SearchExerciseHitDto(
                e.Id,
                e.LessonId,
                e.Title,
                e.Description,
                e.Difficulty))
            .ToListAsync(ct);

        return new SearchResultDto(
            trimmed,
            limit,
            lessons,
            glossary,
            exercises,
            lessons.Count + glossary.Count + exercises.Count);
    }

    private static string? BuildSnippet(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var trimmed = content.Trim();
        return trimmed.Length <= MaxSnippetLength
            ? trimmed
            : string.Concat(trimmed.AsSpan(0, MaxSnippetLength), "...");
    }
}
