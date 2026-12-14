using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/subjects")]
[Authorize]
public class SubjectsController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly ILogger<SubjectsController> _logger;

    public SubjectsController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        ILogger<SubjectsController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _logger = logger;
    }

    // GET /api/v1/subjects
    [HttpGet]
    public async Task<ActionResult<List<SubjectDto>>> GetSubjects(CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        var isStudent = _currentUser.IsAuthenticated &&
            string.Equals(_currentUser.Role, "student", StringComparison.OrdinalIgnoreCase);

        var subjects = await _db.Subjects
            .AsNoTracking()
            .Where(s => !s.IsDeleted)
            .Select(s => new
            {
                s.Id,
                s.TitleAr,
                s.TitleEn,
                s.Description,
                TotalLessons = s.Units
                    .Where(u => !u.IsDeleted)
                    .SelectMany(u => u.Lessons.Where(l => !l.IsDeleted))
                    .Count(),
                CompletedLessons = isStudent
                    ? _db.Progresses
                        .Count(p => p.StudentId == studentId &&
                                    p.Status == ProgressStatus.Completed &&
                                    p.Lesson.Unit.SubjectId == s.Id &&
                                    !p.Lesson.IsDeleted &&
                                    !p.Lesson.Unit.IsDeleted &&
                                    !p.Lesson.Unit.Subject.IsDeleted)
                    : 0
            })
            .ToListAsync(ct);

        var result = subjects.Select(s => new SubjectDto(
            s.Id,
            s.TitleAr,
            s.TitleEn,
            s.Description,
            s.TotalLessons,
            s.CompletedLessons,
            s.TotalLessons > 0
                ? Math.Round((decimal)s.CompletedLessons / s.TotalLessons * 100m, 1)
                : 0m
        )).ToList();

        return Ok(result);
    }

    // GET /api/v1/subjects/{id}/units
    [HttpGet("{id:guid}/units")]
    public async Task<ActionResult<List<UnitDto>>> GetSubjectUnits(Guid id, CancellationToken ct)
    {
        var subjectExists = await _db.Subjects
            .AsNoTracking()
            .AnyAsync(s => s.Id == id && !s.IsDeleted, ct);

        if (!subjectExists)
        {
            throw new NotFoundException("Subject", id);
        }

        var studentId = _currentUser.UserId;
        var isStudent = _currentUser.IsAuthenticated &&
            string.Equals(_currentUser.Role, "student", StringComparison.OrdinalIgnoreCase);

        var units = await _db.Units
            .AsNoTracking()
            .WhereActive()
            .Where(u => u.SubjectId == id)
            .OrderBy(u => u.OrderIndex)
            .Select(u => new UnitDto(
                u.Id,
                u.SubjectId,
                u.TitleAr,
                u.TitleEn,
                u.Description,
                u.OrderIndex,
                u.Lessons
                    .Where(l => !l.IsDeleted)
                    .OrderBy(l => l.OrderIndex)
                    .Select(l => new LessonSummaryDto(
                        l.Id,
                        l.TitleAr,
                        l.TitleEn,
                        l.OrderIndex,
                        isStudent
                            ? (_db.Progresses
                                .Where(p => p.StudentId == studentId && p.LessonId == l.Id)
                                .Select(p => p.Status)
                                .FirstOrDefault())
                            : ProgressStatus.NotStarted,
                        l.Exercises.Any(e => !e.IsDeleted),
                        l.TextbookReference,
                        l.EstimatedDuration
                    ))
                    .ToList()
            ))
            .ToListAsync(ct);

        return Ok(units);
    }
}

