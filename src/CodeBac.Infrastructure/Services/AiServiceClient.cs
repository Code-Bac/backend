using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace CodeBac.Infrastructure.Services;

public class AiServiceClient : IAiService
{
    private const int MaxAnswerLength = 8000;
    private const int MaxFeedbackLength = 8000;
    private const int MaxHintLength = 4000;
    private const int MaxTitleLength = 256;
    private const int MaxSourceIdLength = 128;
    private const int MaxSourcesCount = 20;
    private const int MaxQuestionsCount = 20;
    private const int MaxOptionsCount = 6;
    private const int MaxSuggestionsCount = 3;
    private const int MaxSuggestionTitleLength = 200;
    private const int MaxSuggestionWhyLength = 1000;
    private const int MaxSuggestionExampleLength = 1000;
    private const int MaxSyntaxErrorLength = 500;
    private const int MaxSummaryLength = 16000;
    private const int MaxMainPointsCount = 20;
    private const int MaxMainPointLength = 500;
    private const int MaxKeyConceptsCount = 30;
    private const int MaxConceptTermLength = 200;
    private const int MaxConceptDefinitionLength = 1000;

    private readonly HttpClient _http;
    private readonly IOptionsMonitor<AiServiceOptions> _options;
    private readonly ILogger<AiServiceClient> _logger;

    public AiServiceClient(
        HttpClient http,
        IOptionsMonitor<AiServiceOptions> options,
        ILogger<AiServiceClient> logger)
    {
        _http = http;
        _options = options;
        _logger = logger;
    }

    private bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.CurrentValue.BaseUrl) ||
        _http.BaseAddress is not null;

    public async Task<TutorResponseDto> AskTutorAsync(TutorRequestDto request, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            var offlineAnswer = request.Mode == TutorModes.Solver
                ? string.Equals(request.Language, "en", StringComparison.OrdinalIgnoreCase)
                    ? "Step 1: Break the problem into inputs, processing, and expected output. What is the first input your program needs to read?"
                    : "الخطوة 1: قسّم المسألة إلى مدخلات ومعالجة ومخرجات متوقعة. ما أول مدخل يحتاج برنامجك إلى قراءته؟"
                : "The AI Tutor is currently in offline mode. Please review textbook lesson materials.";

            return new TutorResponseDto(
                offlineAnswer,
                ["Textbook"],
                [],
                outOfScope: false,
                mode: request.Mode);
        }

        var payload = await SendJsonAsync<AiTutorHttpPayload>(
            () => CreatePostRequest("/tutor/ask", request),
            "AI Tutor",
            ErrorCodes.AiUnavailable,
            ct);

        if (payload is null || string.IsNullOrWhiteSpace(payload.Answer))
        {
            throw new ServiceUnavailableException("AI Tutor service returned an empty answer.", ErrorCodes.AiUnavailable);
        }

        var answer = Truncate(payload.Answer, MaxAnswerLength);
        var sources = SanitizeSources(payload.Sources);
        var citations = sources.Count > 0
            ? sources.Select(s => s.Title).ToList()
            : (payload.Citations ?? [])
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => Truncate(c, MaxTitleLength))
                .Take(MaxSourcesCount)
                .ToList();

        return new TutorResponseDto(answer, citations, sources, payload.OutOfScope, request.Mode);
    }

    public async Task<IndexedLessonsResponseDto> GetIndexedLessonsAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new IndexedLessonsResponseDto([]);
        }

        var payload = await SendJsonAsync<IndexedLessonsResponseDto>(
            () => CreateGetRequest("/lessons"),
            "AI indexed lessons",
            ErrorCodes.AiUnavailable,
            ct);

        var sanitized = (payload?.Lessons ?? [])
            .Where(l => IsValidIdentifier(l.LessonId) && !string.IsNullOrWhiteSpace(l.Title))
            .Take(500)
            .Select(l => new IndexedLessonDto(
                l.LessonId.Trim(),
                Truncate(l.Title, MaxTitleLength),
                string.IsNullOrWhiteSpace(l.UnitTitle) ? null : Truncate(l.UnitTitle, MaxTitleLength)))
            .ToList();

        return new IndexedLessonsResponseDto(sanitized);
    }

    public async Task<CodeReviewResponseDto> ReviewCodeAsync(CodeReviewRequestDto request, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new CodeReviewResponseDto(string.Empty);
        }

        var payload = await SendJsonAsync<CodeReviewHttpPayload>(
            () => CreatePostRequest("/internal/code-review", request),
            "AI code review",
            ErrorCodes.AiFeedbackUnavailable,
            ct);

        if (payload is null || string.IsNullOrWhiteSpace(payload.Feedback))
        {
            throw new ServiceUnavailableException("AI feedback service returned empty feedback.", ErrorCodes.AiFeedbackUnavailable);
        }

        var suggestions = SanitizeSuggestions(payload.Suggestions);
        var syntaxError = string.IsNullOrWhiteSpace(payload.SyntaxError)
            ? null
            : Truncate(payload.SyntaxError, MaxSyntaxErrorLength);

        return new CodeReviewResponseDto(
            Truncate(payload.Feedback, MaxFeedbackLength),
            payload.LooksCorrect,
            suggestions,
            syntaxError);
    }

    public async Task<HintResponseDto> GetHintAsync(HintRequestDto request, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new HintResponseDto(string.Empty, IsFallback: true);
        }

        var payload = await SendJsonAsync<HintHttpPayload>(
            () => CreatePostRequest("/internal/hint", request),
            "AI hint",
            ErrorCodes.AiUnavailable,
            ct);

        if (payload is null)
        {
            throw new ServiceUnavailableException("AI hint service returned an empty hint.", ErrorCodes.AiUnavailable);
        }

        if (payload.IsFallback)
        {
            return new HintResponseDto(string.Empty, IsFallback: true);
        }

        if (string.IsNullOrWhiteSpace(payload.Hint))
        {
            throw new ServiceUnavailableException("AI hint service returned an empty hint.", ErrorCodes.AiUnavailable);
        }

        return new HintResponseDto(Truncate(payload.Hint, MaxHintLength), IsFallback: false);
    }

    public async Task<IReadOnlyList<GeneratedQuestionDto>> GenerateQuestionsAsync(
        GenerateQuestionsRequestDto request, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            _logger.LogWarning("AI question generation requested but AiService:BaseUrl is not configured.");
            return [];
        }

        var payload = await SendJsonAsync<GenerationPayload>(
            () => CreatePostRequest("/internal/generate-questions", request),
            "AI question generation",
            ErrorCodes.AiUnavailable,
            ct,
            timeoutSecondsOverride: _options.CurrentValue.EffectiveQuestionGenerationTimeoutSeconds);

        if (payload?.Questions is null || payload.Questions.Count == 0)
        {
            throw new ValidationAppException(
                "AI service returned an invalid question generation payload.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["questions"] = ["AI response must include at least one generated question."]
                },
                ErrorCodes.InvalidSnapshot);
        }

        var requestedTotal = (request.McqCount is not null || request.TrueFalseCount is not null)
            ? (request.McqCount ?? 0) + (request.TrueFalseCount ?? 0)
            : request.Count;
        var limit = Math.Clamp(requestedTotal > 0 ? requestedTotal : request.Count, 1, MaxQuestionsCount);
        var slice = payload.Questions.Take(limit).ToList();
        var validated = new List<GeneratedQuestionDto>(slice.Count);

        for (var i = 0; i < slice.Count; i++)
        {
            var q = slice[i];
            if (q is null ||
                string.IsNullOrWhiteSpace(q.QuestionText) ||
                q.Options is null ||
                q.Options.Count < 2 ||
                q.Options.Count > MaxOptionsCount ||
                q.Options.Any(string.IsNullOrWhiteSpace) ||
                q.CorrectIndex is null ||
                q.CorrectIndex.Value < 0 ||
                q.CorrectIndex.Value >= q.Options.Count)
            {
                throw new ValidationAppException(
                    "AI service returned an invalid generated question payload.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        [$"questions[{i}]"] = ["Generated question must have non-empty text, 2 to 6 non-empty options, and a valid correctIndex."]
                    },
                    ErrorCodes.InvalidSnapshot);
            }

            var questionType = QuestionTypes.Normalize(q.QuestionType);

            validated.Add(new GeneratedQuestionDto(
                Truncate(q.QuestionText, 2000),
                Truncate(string.IsNullOrWhiteSpace(q.Difficulty) ? "Medium" : q.Difficulty, 32),
                q.Options.Select(o => Truncate(o, 500)).ToList(),
                q.CorrectIndex.Value,
                string.IsNullOrWhiteSpace(q.Explanation) ? null : Truncate(q.Explanation, 2000),
                questionType));
        }

        return validated;
    }

    public async Task<SummarizeLessonResponseDto> SummarizeLessonAsync(
        SummarizeLessonRequestDto request, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            throw new ServiceUnavailableException(
                "AI summary service is not configured.",
                ErrorCodes.AiUnavailable,
                new Dictionary<string, object?> { ["aiReason"] = "not_configured" });
        }

        var payload = await SendJsonAsync<SummarizeLessonHttpPayload>(
            () => CreatePostRequest("/internal/summarize-pdf", request),
            "AI lesson summary",
            ErrorCodes.AiUnavailable,
            ct);

        if (payload is null || string.IsNullOrWhiteSpace(payload.Summary))
        {
            throw new ServiceUnavailableException(
                "AI summary service returned an empty summary.",
                ErrorCodes.AiUnavailable);
        }

        var lessonTitle = Truncate(
            string.IsNullOrWhiteSpace(payload.LessonTitle) ? request.LessonTitle : payload.LessonTitle,
            MaxTitleLength);

        var summary = Truncate(payload.Summary, MaxSummaryLength);

        var mainPoints = (payload.MainPoints ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Take(MaxMainPointsCount)
            .Select(p => Truncate(p, MaxMainPointLength))
            .ToList();

        var keyConcepts = new List<SummaryConceptDto>();
        var seenTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in payload.KeyConcepts ?? [])
        {
            if (keyConcepts.Count >= MaxKeyConceptsCount)
            {
                break;
            }

            if (item is null ||
                string.IsNullOrWhiteSpace(item.Term) ||
                string.IsNullOrWhiteSpace(item.Definition))
            {
                continue;
            }

            var term = Truncate(item.Term, MaxConceptTermLength);
            if (!seenTerms.Add(term))
            {
                continue;
            }

            keyConcepts.Add(new SummaryConceptDto(
                term,
                Truncate(item.Definition, MaxConceptDefinitionLength)));
        }

        return new SummarizeLessonResponseDto(lessonTitle, summary, mainPoints, keyConcepts);
    }

    public async Task<IndexContentResponseDto> IndexContentAsync(IndexContentRequestDto request, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new IndexContentResponseDto(0);
        }

        var payload = await SendJsonAsync<IndexContentResponseDto>(
            () => CreatePostRequest("/internal/index", request),
            "AI indexing",
            ErrorCodes.AiUnavailable,
            ct);

        return new IndexContentResponseDto(Math.Max(0, payload?.ChunksIndexed ?? 0));
    }

    public async Task<AiHealthResponseDto> CheckHealthAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new AiHealthResponseDto(false);
        }

        try
        {
            var payload = await SendJsonAsync<AiHealthResponseDto>(
                () => CreateGetRequest("/internal/health"),
                "AI health check",
                ErrorCodes.AiUnavailable,
                ct);
            return new AiHealthResponseDto(payload?.Ok ?? false);
        }
        catch (ServiceUnavailableException)
        {
            return new AiHealthResponseDto(false);
        }
    }

    private async Task<TPayload?> SendJsonAsync<TPayload>(
        Func<HttpRequestMessage> buildRequest,
        string operationName,
        string errorCode,
        CancellationToken ct,
        int? timeoutSecondsOverride = null)
    {
        var timeoutSeconds = Math.Clamp(timeoutSecondsOverride ?? _options.CurrentValue.TimeoutSeconds, 1, 300);
        var resilienceContext = ResilienceContextPool.Shared.Get(ct);
        resilienceContext.Properties.Set(AiErrorParser.RequestTimeoutKey, TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            using var msg = buildRequest();
            msg.SetResilienceContext(resilienceContext);
            using var response = await _http.SendAsync(msg, ct);
            if (!response.IsSuccessStatusCode)
            {
                var aiReason = await AiErrorParser.TryExtractDetailCodeAsync(response, ct);
                _logger.LogWarning(
                    "{Operation} returned status {StatusCode} (aiReason={AiReason}).",
                    operationName,
                    response.StatusCode,
                    aiReason ?? "none");

                var details = aiReason is not null
                    ? new Dictionary<string, object?> { ["aiReason"] = aiReason }
                    : null;
                throw new ServiceUnavailableException($"{operationName} failed.", errorCode, details);
            }

            return await response.Content.ReadFromJsonAsync<TPayload>(
                CodeBacJsonOptions.Default, ct);
        }
        catch (ServiceUnavailableException)
        {
            throw;
        }
        catch (BrokenCircuitException ex)
        {
            _logger.LogWarning(ex, "{Operation} circuit breaker is open.", operationName);
            throw new ServiceUnavailableException(
                $"{operationName} temporarily unavailable.",
                errorCode,
                new Dictionary<string, object?> { ["aiReason"] = "circuit_open" });
        }
        catch (TimeoutRejectedException ex)
        {
            _logger.LogWarning(ex, "{Operation} timed out after {TimeoutSeconds}s.", operationName, timeoutSeconds);
            throw new ServiceUnavailableException(
                $"{operationName} timed out.",
                errorCode,
                new Dictionary<string, object?> { ["aiReason"] = "timeout" });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("{Operation} timed out after {TimeoutSeconds}s.", operationName, timeoutSeconds);
            throw new ServiceUnavailableException(
                $"{operationName} timed out.",
                errorCode,
                new Dictionary<string, object?> { ["aiReason"] = "timeout" });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            var reason = ex is HttpRequestException ? "connection" : "other";
            _logger.LogError(ex, "{Operation} failed to communicate with AI service.", operationName);
            throw new ServiceUnavailableException(
                $"{operationName} unreachable.",
                errorCode,
                new Dictionary<string, object?> { ["aiReason"] = reason });
        }
        finally
        {
            ResilienceContextPool.Shared.Return(resilienceContext);
        }
    }

    private HttpRequestMessage CreatePostRequest<T>(string path, T payload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, BuildTargetUri(path))
        {
            Content = JsonContent.Create(payload, options: CodeBacJsonOptions.Default)
        };
        AttachInternalKeyIfNeeded(req);
        return req;
    }

    private HttpRequestMessage CreateGetRequest(string path)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, BuildTargetUri(path));
        AttachInternalKeyIfNeeded(req);
        return req;
    }

    private Uri BuildTargetUri(string path)
    {
        if (_http.BaseAddress is not null)
        {
            return new Uri(path, UriKind.Relative);
        }

        var configuredBase = _options.CurrentValue.BaseUrl?.TrimEnd('/');
        return new Uri($"{configuredBase}{path}", UriKind.Absolute);
    }

    private void AttachInternalKeyIfNeeded(HttpRequestMessage request)
    {
        var key = _options.CurrentValue.InternalKey;
        if (!string.IsNullOrWhiteSpace(key) && !request.Headers.Contains("X-Internal-Key"))
        {
            request.Headers.TryAddWithoutValidation("X-Internal-Key", key);
        }
    }

    private static IReadOnlyList<TutorSourceDto> SanitizeSources(IReadOnlyList<TutorSourceDto>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return [];
        }

        return raw
            .Where(s =>
                !string.IsNullOrWhiteSpace(s.SourceType) &&
                IsValidIdentifier(s.SourceId) &&
                !string.IsNullOrWhiteSpace(s.Title))
            .Take(MaxSourcesCount)
            .Select(s => new TutorSourceDto(
                Truncate(s.SourceType, 32),
                s.SourceId.Trim(),
                Truncate(s.Title, MaxTitleLength)))
            .ToList();
    }

    private static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxSourceIdLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<CodeReviewSuggestionDto>? SanitizeSuggestions(
        IReadOnlyList<CodeReviewSuggestionHttpPayload?>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return null;
        }

        var sanitized = new List<CodeReviewSuggestionDto>(Math.Min(raw.Count, MaxSuggestionsCount));
        foreach (var item in raw)
        {
            if (sanitized.Count >= MaxSuggestionsCount)
            {
                break;
            }

            if (item is null ||
                string.IsNullOrWhiteSpace(item.Title) ||
                string.IsNullOrWhiteSpace(item.Why))
            {
                continue;
            }

            var example = TrimCode(item.Example, MaxSuggestionExampleLength);
            sanitized.Add(new CodeReviewSuggestionDto(
                Truncate(item.Title, MaxSuggestionTitleLength),
                Truncate(item.Why, MaxSuggestionWhyLength),
                example));
        }

        return sanitized.Count == 0 ? null : sanitized;
    }

    private static string? TrimCode(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim('\r', '\n');
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string Truncate(string? value, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private sealed record AiTutorHttpPayload(
        string? Answer,
        IReadOnlyList<TutorSourceDto>? Sources,
        bool OutOfScope,
        IReadOnlyList<string>? Citations = null);

    private sealed record CodeReviewSuggestionHttpPayload(
        string? Title,
        string? Why,
        string? Example = null);

    private sealed record CodeReviewHttpPayload(
        string? Feedback,
        bool? LooksCorrect,
        IReadOnlyList<CodeReviewSuggestionHttpPayload?>? Suggestions,
        string? SyntaxError);

    private sealed record HintHttpPayload(
        string? Hint,
        bool IsFallback = false);

    private sealed record GeneratedQuestionHttpPayload(
        string? QuestionText,
        string? Difficulty,
        IReadOnlyList<string?>? Options,
        int? CorrectIndex,
        string? Explanation,
        string? QuestionType = null);

    private sealed record SummaryConceptHttpPayload(
        string? Term,
        string? Definition);

    private sealed record SummarizeLessonHttpPayload(
        string? LessonTitle,
        string? Summary,
        IReadOnlyList<string?>? MainPoints,
        IReadOnlyList<SummaryConceptHttpPayload?>? KeyConcepts);

    private sealed record GenerationPayload(IReadOnlyList<GeneratedQuestionHttpPayload?>? Questions);
}
