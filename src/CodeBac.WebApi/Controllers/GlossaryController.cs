using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/glossary")]
[Authorize]
public class GlossaryController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly ILogger<GlossaryController> _logger;

    public GlossaryController(
        CodeBacDbContext db,
        ILogger<GlossaryController> logger)
    {
        _db = db;
        _logger = logger;
    }

    // GET /api/v1/glossary?search=...&page=1&pageSize=20
    [HttpGet]
    public async Task<ActionResult<PagedResult<GlossaryTermDto>>> GetGlossaryTerms(
        [FromQuery] string? search = null,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.GlossaryTerms
            .AsNoTracking()
            .Where(t => !t.IsDeleted);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var rawSearch = search.Trim();
            var normalizedSearch = ArabicTextNormalizer.Normalize(rawSearch);

            query = query.Where(t =>
                EF.Functions.ILike(t.TermArNormalized, $"%{normalizedSearch}%") ||
                EF.Functions.ILike(t.DefinitionArNormalized, $"%{normalizedSearch}%") ||
                EF.Functions.ILike(t.TermEn, $"%{rawSearch}%") ||
                EF.Functions.ILike(t.DefinitionEn, $"%{rawSearch}%"));
        }

        var result = await query
            .OrderBy(t => t.TermEn)
            .ThenBy(t => t.Id)
            .Select(t => new GlossaryTermDto(
                t.Id,
                t.TermAr,
                t.TermEn,
                t.DefinitionAr,
                t.DefinitionEn
            ))
            .ToPagedResultAsync(page, pageSize, ct);

        return Ok(result);
    }
}

