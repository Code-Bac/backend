using System.Net.Http.Json;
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

    public async Task<string> GetCodeFeedbackAsync(string code, string exerciseDescription, CancellationToken ct = default)
    {
        var baseUrl = _config["AiService:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return "Good job attempting the problem! Keep practicing structured programming constructs.";
        }

        try
        {
            var payload = new { code, description = exerciseDescription };
            var response = await _http.PostAsJsonAsync("/internal/v1/code-feedback", payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                return "AI feedback is temporarily unavailable.";
            }

            var result = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(cancellationToken: ct);
            return result?.GetValueOrDefault("feedback") ?? "Feedback generated.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get AI code feedback.");
            return "AI feedback is temporarily unavailable.";
        }
    }
}

