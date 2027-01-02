using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/lessons")]
[Authorize]
public class LessonsController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly ILessonCompletionService _lessonCompletion;
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<LessonsController> _logger;

    public LessonsController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        ILessonCompletionService lessonCompletion,
        IIdempotencyService idempotency,
        ILogger<LessonsController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _lessonCompletion = lessonCompletion;
        _idempotency = idempotency;
        _logger = logger;
    }

    // GET /api/v1/lessons/{id}
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<LessonDetailDto>> GetLesson(Guid id, CancellationToken ct)
    {
        var lesson = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .Where(l => l.Id == id)
            .Include(l => l.Resources.Where(r => !r.IsDeleted))
            .Include(l => l.Summaries.Where(s => !s.IsDeleted))
            .Include(l => l.GlossaryTerms.Where(gt => !gt.Term.IsDeleted))
                .ThenInclude(gt => gt.Term)
            .FirstOrDefaultAsync(ct);

        if (lesson == null)
        {
            throw new NotFoundException("Lesson", id);
        }

        var studentId = _currentUser.UserId;
        var isStudent = _currentUser.IsAuthenticated &&
            string.Equals(_currentUser.Role, "student", StringComparison.OrdinalIgnoreCase);

        var currentStatus = ProgressStatus.NotStarted;

        if (isStudent && studentId != Guid.Empty)
        {
            var now = DateTime.UtcNow;
            var newId = Guid.NewGuid();
            var inProgress = ProgressStatus.InProgress.ToString();
            var notStarted = ProgressStatus.NotStarted.ToString();

            // Atomic upsert eliminates concurrent first-GET duplicate key races on UX_PROGRESS_student_lesson.
            await _db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""PROGRESS"" (progress_id, student_id, lesson_id, status, completion_percentage, last_accessed_at, created_at)
                VALUES ({newId}, {studentId}, {id}, {inProgress}, 0, {now}, {now})
                ON CONFLICT (student_id, lesson_id) DO UPDATE
                SET status = CASE WHEN ""PROGRESS"".status = {notStarted} THEN {inProgress} ELSE ""PROGRESS"".status END,
                    last_accessed_at = {now};", ct);

            currentStatus = await _db.Progresses
                .AsNoTracking()
                .Where(p => p.StudentId == studentId && p.LessonId == id)
                .Select(p => p.Status)
                .FirstOrDefaultAsync(ct);
        }

        var exerciseCount = await _db.Exercises
            .CountAsync(e => e.LessonId == id && !e.IsDeleted, ct);

        var videoResource = lesson.Resources
            .FirstOrDefault(r => string.Equals(r.ResourceType, "video", StringComparison.OrdinalIgnoreCase));

        var primarySummary = lesson.Summaries.FirstOrDefault();
        SummaryDto? summaryDto = primarySummary != null
            ? new SummaryDto(primarySummary.Id, primarySummary.LessonId, primarySummary.Scope, primarySummary.Content)
            : null;

        var resourcesDto = lesson.Resources
            .Select(r => new LearningResourceDto(r.Id, r.LessonId, r.ResourceType, r.Url, r.Title))
            .ToList();

        var glossaryDto = lesson.GlossaryTerms
            .Where(gt => gt.Term is { IsDeleted: false })
            .Select(gt => new GlossaryTermDto(
                gt.Term.Id,
                gt.Term.TermAr,
                gt.Term.TermEn,
                gt.Term.DefinitionAr,
                gt.Term.DefinitionEn))
            .ToList();

        var result = new LessonDetailDto(
            lesson.Id,
            lesson.UnitId,
            lesson.TitleAr,
            lesson.TitleEn,
            lesson.Content,
            videoResource?.Url,
            summaryDto,
            resourcesDto,
            glossaryDto,
            exerciseCount,
            currentStatus,
            lesson.TextbookReference,
            lesson.EstimatedDuration
        );

        return Ok(result);
    }

    // GET /api/v1/lessons/{id}/summary
    [HttpGet("{id:guid}/summary")]
    public async Task<ActionResult<LessonSummaryContentDto>> GetLessonSummary(Guid id, CancellationToken ct)
    {
        var lesson = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .Where(l => l.Id == id && !l.Unit.IsDeleted && !l.Unit.Subject.IsDeleted)
            .Select(l => new
            {
                l.Id,
                l.TitleAr,
                l.TitleEn,
                Summaries = l.Summaries
                    .Where(s => !s.IsDeleted)
                    .OrderBy(s => s.Scope)
                    .ThenBy(s => s.CreatedAt)
                    .ThenBy(s => s.Id)
                    .Select(s => new SummaryDto(s.Id, s.LessonId, s.Scope, s.Content))
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        if (lesson is null)
        {
            throw new NotFoundException("Lesson", id);
        }

        return Ok(new LessonSummaryContentDto(
            lesson.Id,
            lesson.TitleAr,
            lesson.TitleEn,
            lesson.Summaries));
    }

    // PATCH /api/v1/lessons/{id}/progress
    [HttpPatch("{id:guid}/progress")]
    [Authorize(Roles = "student")]
    public async Task<IActionResult> UpdateProgress(Guid id, [FromBody] ProgressUpdateDto dto, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"lesson-progress:{studentId}:{id}",
            requestPayload: dto,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteUpdateProgressAsync(id, studentId, dto, token),
            ct);
    }

    private async Task<object> ExecuteUpdateProgressAsync(
        Guid id,
        Guid studentId,
        ProgressUpdateDto dto,
        CancellationToken ct)
    {
        var result = await _lessonCompletion.UpdateManualLessonProgressAsync(
            studentId, id, dto.Status, DateTime.UtcNow, ct);

        return new
        {
            lessonId = id,
            status = result.Status.ToString().ToLowerInvariant(),
            completionPercentage = result.CompletionPercentage,
            pointsAwarded = result.PointsAwarded
        };
    }
}

