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
    private readonly ILogger<AiController> _logger;

    public AiController(
        CodeBacDbContext db,
        IAiService aiService,
        IWeakTopicService weakTopics,
        ICurrentUserService currentUser,
        ILogger<AiController> logger)
    {
        _db = db;
        _aiService = aiService;
        _weakTopics = weakTopics;
        _currentUser = currentUser;
        _logger = logger;
    }

    // POST /api/v1/ai/tutor
    // Socratic AI tutor proxy (Task BE-13): assembles the student's weak topics and recent
    // chat history, dispatches to the FastAI service, and logs the exchange in AI_INTERACTIONS.
    [HttpPost("tutor")]
    public async Task<ActionResult<TutorResponseDto>> AskTutor(
        [FromBody] TutorQueryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new AppException("Query cannot be empty.", "INVALID_QUERY", 400);
        }

        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        // Weak topics feed the tutor's Socratic context (Task BE-12 → BE-13 integration).
        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);

        var recent = await _db.AiInteractions
            .AsNoTracking()
            .Where(i => i.StudentId == studentId)
            .OrderByDescending(i => i.CreatedAt)
            .Take(10)
            .Select(i => new { i.Prompt, i.Response, i.CreatedAt })
            .ToListAsync(ct);

        var history = recent
            .OrderBy(i => i.CreatedAt)
            .SelectMany(i => new[]
            {
                new TutorHistoryMessageDto("user", Truncate(i.Prompt, 200)),
                new TutorHistoryMessageDto("assistant", Truncate(i.Response, 400))
            })
            .ToList();

        var tutorResponse = await _aiService.AskTutorAsync(
            new TutorRequestDto(
                Message: request.Query.Trim(),
                History: history,
                WeakTopics: weakTopics.Select(t => t.LessonTitleEn).ToList(),
                LessonId: request.LessonId,
                Language: "ar"),
            ct);

        _db.AiInteractions.Add(new AiInteraction
        {
            StudentId = studentId,
            LessonId = request.LessonId,
            Prompt = request.Query.Trim(),
            Response = tutorResponse.Answer,
            CreatedAt = DateTime.UtcNow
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

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
