using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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
    // Socratic AI tutor proxy (Task BE-13 / D2 / D6): assembles the student's weak topics and recent
    // chat history without any PII, supports optional step-by-step solver mode with solution-reveal
    // gating before an attempt, dispatches to codebac-ai, and persists the structured exchange.
    [HttpPost("tutor")]
    [EnableRateLimiting("ai")]
    public async Task<ActionResult<TutorResponseDto>> AskTutor(
        [FromBody] TutorQueryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new AppException("Query cannot be empty.", ErrorCodes.InvalidQuery, 400);
        }

        var language = NormalizeLanguage(request.Language);
        var mode = NormalizeMode(request.Mode);
        var selectedText = NormalizeSelectedText(request.SelectedText);

        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        Guid? effectiveLessonId = request.LessonId;
        string? lessonName = null;
        var allowFullSolution = false;
        var protectedSolutions = new List<string>();

        if (request.ExerciseId.HasValue)
        {
            var exerciseId = request.ExerciseId.Value;
            var exercise = await _db.Exercises
                .AsNoTracking()
                .WhereActive()
                .Where(e => e.Id == exerciseId)
                .Select(e => new
                {
                    e.Id,
                    e.LessonId,
                    e.SolutionCode,
                    e.Lesson.AiLessonKey,
                    e.Lesson.TitleAr
                })
                .FirstOrDefaultAsync(ct);

            if (exercise is null)
            {
                throw new NotFoundException("Exercise", exerciseId);
            }

            if (request.LessonId.HasValue && request.LessonId.Value != exercise.LessonId)
            {
                throw new ValidationAppException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        ["exerciseId"] = ["Exercise does not belong to the specified lesson."]
                    });
            }

            effectiveLessonId = exercise.LessonId;
            lessonName = ResolveLessonName(exercise.AiLessonKey, exercise.TitleAr);

            if (mode == TutorModes.Solver)
            {
                var submissions = await _db.ExerciseSubmissions
                    .AsNoTracking()
                    .Where(s => s.StudentId == studentId && s.ExerciseId == exercise.Id)
                    .ToListAsync(ct);

                var state = Exercise.DeriveState(submissions);
                allowFullSolution = Exercise.IsSolutionUnlocked(state);
                if (!allowFullSolution && !string.IsNullOrWhiteSpace(exercise.SolutionCode))
                {
                    protectedSolutions.Add(exercise.SolutionCode);
                }
            }
        }
        else if (effectiveLessonId.HasValue)
        {
            var lessonId = effectiveLessonId.Value;
            var lesson = await _db.Lessons
                .AsNoTracking()
                .WhereActive()
                .Where(l => l.Id == lessonId)
                .Select(l => new { l.AiLessonKey, l.TitleAr })
                .FirstOrDefaultAsync(ct);

            if (lesson is null)
            {
                throw new NotFoundException("Lesson", lessonId);
            }

            lessonName = ResolveLessonName(lesson.AiLessonKey, lesson.TitleAr);

            if (mode == TutorModes.Solver)
            {
                var lessonExercises = await _db.Exercises
                    .AsNoTracking()
                    .WhereActive()
                    .Where(e => e.LessonId == lessonId && !string.IsNullOrWhiteSpace(e.SolutionCode))
                    .Select(e => e.SolutionCode!)
                    .ToListAsync(ct);
                protectedSolutions.AddRange(lessonExercises);
            }
        }

        // Weak topics feed the tutor's Socratic context (Task BE-12 → BE-13 / D2 integration).
        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);

        var recentQuery = _db.AiInteractions
            .AsNoTracking()
            .Where(i => i.StudentId == studentId && !i.Prompt.StartsWith("HINT_REQUEST:"));

        if (effectiveLessonId.HasValue)
        {
            var lessonId = effectiveLessonId.Value;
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
                LessonId: effectiveLessonId,
                Language: language,
                Mode: mode,
                AllowFullSolution: allowFullSolution,
                LessonName: lessonName,
                SelectedText: selectedText),
            ct);

        var finalAnswer = mode == TutorModes.Solver && !allowFullSolution
            ? GuardSolverAnswer(tutorResponse.Answer, protectedSolutions, language)
            : tutorResponse.Answer;

        var sourcesJson = tutorResponse.Sources.Count > 0
            ? JsonSerializer.Serialize(tutorResponse.Sources, CodeBacJsonOptions.Default)
            : null;

        _db.AiInteractions.Add(new AiInteraction
        {
            StudentId = studentId,
            LessonId = effectiveLessonId,
            Prompt = trimmedQuery,
            Response = finalAnswer,
            SourcesJson = sourcesJson,
            OutOfScope = tutorResponse.OutOfScope,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        });
        await _db.SaveChangesAsync(ct);

        var citations = tutorResponse.Sources.Count > 0
            ? tutorResponse.Sources.Select(s => s.Title).ToList()
            : tutorResponse.Citations;

        return Ok(new TutorResponseDto(
            finalAnswer,
            citations,
            tutorResponse.Sources,
            tutorResponse.OutOfScope,
            mode));
    }

    // GET /api/v1/ai/tutor/history?lessonId=...&page=1&pageSize=20
    [HttpGet("tutor/history")]
    public async Task<ActionResult<PagedResult<TutorHistoryItemDto>>> GetTutorHistory(
        [FromQuery] Guid? lessonId = null,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        var query = _db.AiInteractions
            .AsNoTracking()
            .Where(i => i.StudentId == studentId && !i.Prompt.StartsWith("HINT_REQUEST:"));

        if (lessonId.HasValue)
        {
            var targetLessonId = lessonId.Value;
            query = query.Where(i => i.LessonId == targetLessonId);
        }

        var rawPage = await query
            .OrderByDescending(i => i.CreatedAt)
            .ThenByDescending(i => i.Id)
            .Select(i => new
            {
                i.Id,
                i.LessonId,
                i.Prompt,
                i.Response,
                i.SourcesJson,
                i.OutOfScope,
                i.CreatedAt
            })
            .ToPagedResultAsync(page, pageSize, ct);

        var items = rawPage.Items
            .Select(i => new TutorHistoryItemDto(
                i.Id,
                i.LessonId,
                i.Prompt,
                i.Response,
                ParseSources(i.SourcesJson),
                i.OutOfScope,
                i.CreatedAt))
            .ToList();

        return Ok(new PagedResult<TutorHistoryItemDto>
        {
            Items = items,
            Page = rawPage.Page,
            PageSize = rawPage.PageSize,
            TotalCount = rawPage.TotalCount
        });
    }

    private static IReadOnlyList<TutorSourceDto> ParseSources(string? sourcesJson)
    {
        if (string.IsNullOrWhiteSpace(sourcesJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<TutorSourceDto>>(sourcesJson, CodeBacJsonOptions.Default) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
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

    private static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return TutorModes.Tutor;
        }

        var normalized = mode.Trim().ToLowerInvariant();
        if (normalized is not (TutorModes.Tutor or TutorModes.Solver))
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["mode"] = ["Mode must be 'tutor' or 'solver'."]
                });
        }

        return normalized;
    }

    private static string GuardSolverAnswer(
        string answer,
        IReadOnlyList<string> protectedSolutions,
        string language)
    {
        if (ContainsBlockedSolution(answer, protectedSolutions))
        {
            return string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)
                ? "Let's solve this step by step instead of jumping straight to the full solution. First, try submitting an initial attempt: what inputs does the problem give you, and what should your first line of code compute?"
                : "لنحل المسألة خطوة بخطوة بدلاً من عرض الحل الكامل مباشرة. جرّب أولاً تقديم محاولة مبدئية: ما المدخلات التي تعطيها المسألة، وما أول خطوة يجب أن يحسبها برنامجك؟";
        }

        return answer;
    }

    private static bool ContainsBlockedSolution(string answer, IReadOnlyList<string> protectedSolutions)
    {
        if (answer.Contains("```", StringComparison.Ordinal))
        {
            return true;
        }

        if (protectedSolutions.Count == 0)
        {
            return false;
        }

        var normalizedAnswer = NormalizeCode(answer);
        foreach (var solution in protectedSolutions)
        {
            var normalizedSolution = NormalizeCode(solution);
            if (normalizedSolution.Length >= 8 &&
                normalizedAnswer.Contains(normalizedSolution, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveLessonName(string? aiLessonKey, string titleAr) =>
        !string.IsNullOrWhiteSpace(aiLessonKey) ? aiLessonKey.Trim() : titleAr;

    private static string? NormalizeSelectedText(string? selectedText)
    {
        if (string.IsNullOrWhiteSpace(selectedText))
        {
            return null;
        }

        var trimmed = selectedText.Trim();
        if (trimmed.Length > 1000)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["selectedText"] = ["Selected text must not exceed 1000 characters."]
                });
        }

        return trimmed;
    }

    private static string NormalizeCode(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
