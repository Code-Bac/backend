using CodeBac.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Persistence;

public static class QueryablePaginationExtensions
{
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(
        this IQueryable<T> query,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var totalCount = await query.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;

        List<T> items = offset >= totalCount || offset > int.MaxValue
            ? []
            : await query.Skip((int)offset).Take(pageSize).ToListAsync(ct);

        return new PagedResult<T>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };
    }
}

