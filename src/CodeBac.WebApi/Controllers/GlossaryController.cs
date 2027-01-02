using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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

    // GET /api/v1/glossary?search=...&lessonId=...&page=1&pageSize=20
    [HttpGet]
    [EnableRateLimiting("read-heavy")]
    public async Task<ActionResult<PagedResult<GlossaryTermDto>>> GetGlossaryTerms(
        [FromQuery] string? search = null,
        [FromQuery] Guid? lessonId = null,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.GlossaryTerms
            .AsNoTracking()
            .Where(t => !t.IsDeleted);

        if (lessonId.HasValue)
        {
            var targetLessonId = lessonId.Value;
            query = query.Where(t => t.LessonTerms.Any(lt =>
                lt.LessonId == targetLessonId &&
                !lt.Lesson.IsDeleted &&
                !lt.Lesson.Unit.IsDeleted &&
                !lt.Lesson.Unit.Subject.IsDeleted));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var trimmed = search.Trim();
            if (trimmed.Length > 200)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["search"] = ["Search term cannot exceed 200 characters."]
                    },
                    ErrorCodes.ValidationError);
            }
            var rawSearch = LikePatternHelper.Escape(trimmed);
            var normalized = ArabicTextNormalizer.Normalize(trimmed);

            if (normalized.Length > 0)
            {
                var normalizedSearch = LikePatternHelper.Escape(normalized);
                query = query.Where(t =>
                    EF.Functions.ILike(t.TermArNormalized, $"%{normalizedSearch}%", "\\") ||
                    EF.Functions.ILike(t.DefinitionArNormalized, $"%{normalizedSearch}%", "\\") ||
                    EF.Functions.ILike(t.TermEn, $"%{rawSearch}%", "\\") ||
                    EF.Functions.ILike(t.DefinitionEn, $"%{rawSearch}%", "\\"));
            }
            else
            {
                query = query.Where(t =>
                    EF.Functions.ILike(t.TermEn, $"%{rawSearch}%", "\\") ||
                    EF.Functions.ILike(t.DefinitionEn, $"%{rawSearch}%", "\\"));
            }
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

    // GET /api/v1/glossary/{id}
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<GlossaryTermDetailDto>> GetGlossaryTerm(
        Guid id,
        CancellationToken ct = default)
    {
        var term = await _db.GlossaryTerms
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new
            {
                t.Id,
                t.TermAr,
                t.TermEn,
                t.DefinitionAr,
                t.DefinitionEn,
                LessonIds = t.LessonTerms
                    .Where(lt => !lt.Lesson.IsDeleted && !lt.Lesson.Unit.IsDeleted && !lt.Lesson.Unit.Subject.IsDeleted)
                    .OrderBy(lt => lt.LessonId)
                    .Select(lt => lt.LessonId)
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        if (term is null)
        {
            throw new NotFoundException("GlossaryTerm", id);
        }

        return Ok(new GlossaryTermDetailDto(
            term.Id,
            term.TermAr,
            term.TermEn,
            term.DefinitionAr,
            term.DefinitionEn,
            term.LessonIds));
    }
}

