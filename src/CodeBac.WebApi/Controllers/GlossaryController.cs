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
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        // Strict pagination validation per ADR-009
        if (page < 1 || pageSize < 1)
        {
            throw new AppException(
                "Page and PageSize must be greater than or equal to 1.",
                "VALIDATION_FAILED",
                400);
        }

        // Clamp maximum page size to 50
        pageSize = Math.Min(pageSize, 50);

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

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderBy(t => t.TermEn)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new GlossaryTermDto(
                t.Id,
                t.TermAr,
                t.TermEn,
                t.DefinitionAr,
                t.DefinitionEn
            ))
            .ToListAsync(ct);

        var result = new PagedResult<GlossaryTermDto>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };

        return Ok(result);
    }
}

