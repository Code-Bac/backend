using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/ai")]
[Authorize(Roles = "student")]
public class AiController : ControllerBase
{
    private readonly CodeBacDbContext _db;
    private readonly IAiService _aiService;
    private readonly IWeakTopicService _weakTopics;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AiController> _logger;

    public AiController(
        CodeBacDbContext db,
        IAiService aiService,
        IWeakTopicService weakTopics,
        ICurrentUserService currentUser,
        TimeProvider timeProvider,
        ILogger<AiController> logger)
    {
        _db = db;
        _aiService = aiService;
        _weakTopics = weakTopics;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    // POST /api/v1/ai/tutor
    // Socratic AI tutor proxy (Task BE-13 / D2): assembles the student's weak topics and recent
    // chat history without any PII, dispatches to codebac-ai, and persists the structured exchange.
    [HttpPost("tutor")]
    public async Task<ActionResult<TutorResponseDto>> AskTutor(
        [FromBody] TutorQueryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new AppException("Query cannot be empty.", ErrorCodes.InvalidQuery, 400);
        }

        var language = NormalizeLanguage(request.Language);

        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        if (request.LessonId.HasValue)
        {
            var lessonId = request.LessonId.Value;
            var lessonExists = await _db.Lessons
                .AsNoTracking()
                .WhereActive()
                .AnyAsync(l => l.Id == lessonId, ct);

            if (!lessonExists)
            {
                throw new NotFoundException("Lesson", lessonId);
            }
        }

        // Weak topics feed the tutor's Socratic context (Task BE-12 → BE-13 / D2 integration).
        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);

        var recentQuery = _db.AiInteractions
            .AsNoTracking()
            .Where(i => i.StudentId == studentId && !i.Prompt.StartsWith("HINT_REQUEST:"));

        if (request.LessonId.HasValue)
        {
            var lessonId = request.LessonId.Value;
            recentQuery = recentQuery.Where(i => i.LessonId == lessonId);
        }

        var recent = await recentQuery
            .OrderByDescending(i => i.CreatedAt)
            .ThenByDescending(i => i.Id)
            .Take(10)
            .Select(i => new { i.Prompt, i.Response })
            .ToListAsync(ct);

        var history = recent
            .AsEnumerable()
            .Reverse()
            .SelectMany(i => new[]
            {
                new TutorHistoryMessageDto("user", Truncate(i.Prompt, 200)),
                new TutorHistoryMessageDto("assistant", Truncate(i.Response, 400))
            })
            .ToList();

        var trimmedQuery = request.Query.Trim();

        var tutorResponse = await _aiService.AskTutorAsync(
            new TutorRequestDto(
                Message: trimmedQuery,
                History: history,
                WeakTopics: weakTopics.Select(t => t.LessonTitleEn).ToList(),
                LessonId: request.LessonId,
                Language: language),
            ct);

        var sourcesJson = tutorResponse.Sources.Count > 0
            ? JsonSerializer.Serialize(tutorResponse.Sources, CodeBacJsonOptions.Default)
            : null;

        _db.AiInteractions.Add(new AiInteraction
        {
            StudentId = studentId,
            LessonId = request.LessonId,
            Prompt = trimmedQuery,
            Response = tutorResponse.Answer,
            SourcesJson = sourcesJson,
            OutOfScope = tutorResponse.OutOfScope,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        });
        await _db.SaveChangesAsync(ct);

        var citations = tutorResponse.Sources.Count > 0
            ? tutorResponse.Sources.Select(s => s.Title).ToList()
            : tutorResponse.Citations;

        return Ok(new TutorResponseDto(
            tutorResponse.Answer,
            citations,
            tutorResponse.Sources,
            tutorResponse.OutOfScope));
    }

    private static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return "ar";
        }

        var normalized = language.Trim().ToLowerInvariant();
        if (normalized is not ("ar" or "en"))
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>
                {
                    ["language"] = ["Language must be 'ar' or 'en'."]
                });
        }

        return normalized;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
