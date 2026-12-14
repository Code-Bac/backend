using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Extensions;
using CodeBac.WebApi.Support;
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
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<LessonsController> _logger;

    public LessonsController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        IIdempotencyService idempotency,
        ILogger<LessonsController> logger)
    {
        _db = db;
        _currentUser = currentUser;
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
            var progress = await _db.Progresses
                .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == id);

            if (progress == null)
            {
                progress = new Progress
                {
                    Id = Guid.NewGuid(),
                    StudentId = studentId,
                    LessonId = id,
                    Status = ProgressStatus.InProgress,
                    CompletionPercentage = 0m,
                    LastAccessedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow
                };
                _db.Progresses.Add(progress);
                currentStatus = ProgressStatus.InProgress;
            }
            else
            {
                if (progress.Status == ProgressStatus.NotStarted)
                {
                    progress.Status = ProgressStatus.InProgress;
                }
                progress.LastAccessedAt = DateTime.UtcNow;
                currentStatus = progress.Status;
            }

            await _db.SaveChangesAsync(ct);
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
        var lessonExists = await _db.Lessons
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(l => l.Id == id, ct);

        if (!lessonExists)
        {
            throw new NotFoundException("Lesson", id);
        }

        // Business Rule 1: Check if lesson has exercises
        var exerciseCount = await _db.Exercises
            .CountAsync(e => e.LessonId == id && !e.IsDeleted, ct);

        if (exerciseCount > 0)
        {
            throw new ConflictException(
                "Manual completion is not permitted for lessons containing exercises.",
                "EXERCISES_REQUIRED");
        }

        // Business Rule 2 & 3: If no exercises, allow marking as completed in ACID transaction with atomic raw SQL points update
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        var progress = await _db.Progresses
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == id, ct);

        if (progress == null)
        {
            progress = new Progress
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                LessonId = id,
                Status = dto.Status,
                CompletionPercentage = dto.Status == ProgressStatus.Completed ? 100.0m : 0.0m,
                LastAccessedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };
            _db.Progresses.Add(progress);
        }
        else
        {
            progress.Status = dto.Status;
            if (dto.Status == ProgressStatus.Completed)
            {
                progress.CompletionPercentage = 100.0m;
            }
            progress.LastAccessedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(ct);

        int pointsAwarded = 0;
        if (dto.Status == ProgressStatus.Completed)
        {
            pointsAwarded = await LessonCompletionService.AwardLessonBonusAsync(
                _db, studentId, id, DateTime.UtcNow, ct);
        }

        await tx.CommitAsync(ct);

        return new
        {
            lessonId = id,
            status = progress.Status.ToString().ToLowerInvariant(),
            completionPercentage = progress.CompletionPercentage,
            pointsAwarded
        };
    }
}

