using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Services;

public class AiServiceClient : IAiService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<AiServiceClient> _logger;

    public AiServiceClient(HttpClient http, IConfiguration config, ILogger<AiServiceClient> logger)
    {
        _http = http;
        _config = config;
        _logger = logger;
    }

    public async Task<TutorResponse> AskTutorAsync(TutorRequest request, CancellationToken ct = default)
    {
        var baseUrl = _config["AiService:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new TutorResponse("The AI Tutor is currently in offline mode. Please review textbook lesson materials.", new[] { "Textbook" });
        }

        try
        {
            var response = await _http.PostAsJsonAsync("/internal/v1/tutor", request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AI Tutor API returned status {StatusCode}", response.StatusCode);
                return new TutorResponse("The AI Tutor is temporarily taking a break. Please review the textbook lesson content.", new[] { "Textbook" });
            }

            var result = await response.Content.ReadFromJsonAsync<TutorResponse>(cancellationToken: ct);
            return result ?? new TutorResponse("Unable to parse AI Tutor response.", Array.Empty<string>());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to communicate with AI Tutor microservice.");
            return new TutorResponse("The AI Tutor is temporarily taking a break. Please review the textbook lesson content.", new[] { "Textbook" });
        }
    }

    public async Task<IReadOnlyList<GeneratedQuestionDto>> GenerateQuestionsAsync(
        Guid lessonId, int count, string? difficulty, CancellationToken ct = default)
    {
        var baseUrl = _config["AiService:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            _logger.LogWarning("AI question generation requested but AiService:BaseUrl is not configured.");
            return [];
        }

        try
        {
            var payload = new { lessonId, count, difficulty };
            var response = await _http.PostAsJsonAsync("/internal/v1/generate-questions", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AI question generation returned {StatusCode}", response.StatusCode);
                return [];
            }

            var result = await response.Content
                .ReadFromJsonAsync<GenerationPayload>(cancellationToken: ct);

            return result?.Questions ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate questions via AI service.");
            return [];
        }
    }

    private sealed record GenerationPayload(IReadOnlyList<GeneratedQuestionDto> Questions);

    public async Task<string> GetCodeFeedbackAsync(string code, string exerciseDescription, CancellationToken ct = default)
    {
        var baseUrl = _config["AiService:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            // The AI service is not configured: fail fast and permanently rather than
            // burning the retry budget on a configuration gap.
            return "AI feedback is unavailable.";
        }

        // Communication failures THROW so the AiFeedbackWorker's claim/lease/retry machinery
        // can retry with backoff instead of committing a placeholder as final feedback.
        try
        {
            var payload = new { code, description = exerciseDescription };
            var response = await _http.PostAsJsonAsync("/internal/v1/code-feedback", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AI code-feedback endpoint returned {StatusCode}", response.StatusCode);
                throw new ServiceUnavailableException("AI feedback service failed.", "AI_FEEDBACK_UNAVAILABLE");
            }

            var result = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(cancellationToken: ct);
            return result?.GetValueOrDefault("feedback") ?? "Feedback generated.";
        }
        catch (ServiceUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get AI code feedback.");
            throw new ServiceUnavailableException("AI feedback service unreachable.", "AI_FEEDBACK_UNAVAILABLE");
        }
    }
}

