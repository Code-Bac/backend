using CodeBac.Application.DTOs.Search;
using CodeBac.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/search")]
[Authorize]
[EnableRateLimiting("read-heavy")]
public class SearchController : ControllerBase
{
    private readonly ISearchService _searchService;

    public SearchController(ISearchService searchService)
    {
        _searchService = searchService;
    }

    // GET /api/v1/search?q=...&limit=10
    [HttpGet]
    public async Task<ActionResult<SearchResultDto>> Search(
        [FromQuery] string? q = null,
        [FromQuery] int limit = ISearchService.DefaultLimit,
        CancellationToken ct = default) =>
        Ok(await _searchService.SearchAsync(q, limit, ct));
}
