using CodeBac.Application.DTOs.Search;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Unified search across active lessons, glossary terms, and exercises.
/// </summary>
public interface ISearchService
{
    const int DefaultLimit = 10;

    Task<SearchResultDto> SearchAsync(string? query, int limit = DefaultLimit, CancellationToken ct = default);
}
