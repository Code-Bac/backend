namespace CodeBac.Application.Common;

public class PagedResult<T>
{
    public IReadOnlyList<T> Items { get; init; } = [];
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalCount { get; init; }
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)TotalCount / PageSize) : 0;
    public bool HasPreviousPage => Page > 1;
    public bool HasNextPage => Page < TotalPages;
}

/// <summary>
/// Canonical pagination validation and slicing rules (§15 / A6).
/// </summary>
public static class PagedResult
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public static void Validate(int page, int pageSize)
    {
        Dictionary<string, string[]>? errors = null;

        if (page < 1)
        {
            errors ??= new Dictionary<string, string[]>(StringComparer.Ordinal);
            errors["page"] = ["Page must be greater than or equal to 1."];
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            errors ??= new Dictionary<string, string[]>(StringComparer.Ordinal);
            errors["pageSize"] = [$"PageSize must be between 1 and {MaxPageSize}."];
        }

        if (errors is not null)
        {
            throw new ValidationAppException("One or more validation errors occurred.", errors);
        }
    }

    public static PagedResult<T> Paginate<T>(IReadOnlyList<T> source, int page, int pageSize)
    {
        Validate(page, pageSize);

        var offset = (long)(page - 1) * pageSize;
        IReadOnlyList<T> items = offset >= source.Count || offset > int.MaxValue
            ? []
            : source.Skip((int)offset).Take(pageSize).ToList();

        return new PagedResult<T>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = source.Count
        };
    }
}
