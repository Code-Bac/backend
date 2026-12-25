using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;

namespace CodeBac.IntegrationTests.Fakes;

/// <summary>
/// Deterministic HTTP server fake for the <c>codebac-ai</c> §15.7 contract,
/// reusable across Phase A and Phase D integration tests.
/// </summary>
public sealed class FakeAiHandler : HttpMessageHandler
{
    public sealed record CapturedAiHttpRequest(
        HttpMethod Method,
        string Path,
        string? Body,
        string? InternalKey,
        string? CorrelationId);

    public ConcurrentQueue<CapturedAiHttpRequest> CapturedRequests { get; } = new();

    public bool ForceOutOfScope { get; set; }
    public bool ForceHintFailure { get; set; }
    public bool ForceCodeReviewFailure { get; set; }
    public bool ForceSummaryFailure { get; set; }
    public bool SimulateTimeout { get; set; }
    public string? RawGenerateQuestionsResponseOverride { get; set; }
    public string? RawSummaryResponseOverride { get; set; }
    public string? RawTutorAnswerOverride { get; set; }
    public CodeReviewResponseDto? CodeReviewResponseOverride { get; set; }
    public HintResponseDto? HintResponseOverride { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is not null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : null;

        var internalKey = request.Headers.TryGetValues("X-Internal-Key", out var keyVals)
            ? keyVals.FirstOrDefault()
            : null;

        var correlationId = request.Headers.TryGetValues("X-Correlation-Id", out var corrVals)
            ? corrVals.FirstOrDefault()
            : null;

        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        CapturedRequests.Enqueue(new CapturedAiHttpRequest(request.Method, path, body, internalKey, correlationId));

        if (SimulateTimeout)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        }

        return (request.Method.Method, path) switch
        {
            ("POST", "/tutor/ask") => BuildTutorResponse(body),
            ("GET", "/lessons") => JsonResponse(HttpStatusCode.OK, new IndexedLessonsResponseDto([
                new IndexedLessonDto("11111111-1111-1111-1111-111111111111", "Variables & Types", "Python Fundamentals"),
                new IndexedLessonDto("22222222-2222-2222-2222-222222222222", "While Loops", "Control Flow")
            ])),
            ("POST", "/internal/code-review") => ForceCodeReviewFailure
                ? ErrorResponse(HttpStatusCode.ServiceUnavailable, ErrorCodes.AiFeedbackUnavailable, "Forced code review failure.")
                : JsonResponse(HttpStatusCode.OK, CodeReviewResponseOverride ?? new CodeReviewResponseDto(
                    "Good structure: input parsing is concise and avoids redundant variables.")),
            ("POST", "/internal/hint") => BuildHintResponse(body),
            ("POST", "/internal/generate-questions") => RawGenerateQuestionsResponseOverride is not null
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(RawGenerateQuestionsResponseOverride, Encoding.UTF8, "application/json")
                }
                : JsonResponse(HttpStatusCode.OK, new
            {
                questions = new[]
                {
                    new GeneratedQuestionDto(
                        "What is the output of print(2 ** 3)?",
                        "Easy",
                        ["6", "8", "9"],
                        1,
                        "** is Python's exponentiation operator."),
                    new GeneratedQuestionDto(
                        "Which keyword starts a conditional branch in Python?",
                        "Easy",
                        ["when", "if", "switch"],
                        1,
                        "Python uses if/elif/else for conditional branches.")
                }
            }),
            ("POST", "/internal/summarize-pdf") => ForceSummaryFailure
                ? ErrorResponse(HttpStatusCode.ServiceUnavailable, ErrorCodes.AiUnavailable, "Forced summary failure.")
                : RawSummaryResponseOverride is not null
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(RawSummaryResponseOverride, Encoding.UTF8, "application/json")
                    }
                    : JsonResponse(HttpStatusCode.OK, new SummarizeLessonResponseDto(
                        "التشفير وأمن المعلومات",
                        "يتناول هذا الدرس أساسيات التشفير لحماية البيانات أثناء النقل والتخزين.",
                        ["التشفير المتماثل يستخدم مفتاحًا واحدًا", "التشفير غير المتماثل يستخدم مفتاحين"],
                        [
                            new SummaryConceptDto("التشفير المتماثل", "طريقة تشفير تستخدم نفس المفتاح للتشفير وفك التشفير."),
                            new SummaryConceptDto("المفتاح العام", "مفتاح يُشارك مع الجميع لتشفير الرسائل.")
                        ])),
            ("POST", "/internal/index") => JsonResponse(HttpStatusCode.OK, new IndexContentResponseDto(3)),
            ("GET", "/internal/health") => JsonResponse(HttpStatusCode.OK, new AiHealthResponseDto(true)),
            _ => ErrorResponse(HttpStatusCode.NotFound, ErrorCodes.ResourceNotFound, $"Unknown fake AI route: {path}")
        };
    }

    private HttpResponseMessage BuildTutorResponse(string? body)
    {
        var sources = new[]
        {
            new TutorSourceDto("lesson", "11111111-1111-1111-1111-111111111111", "Lesson 1: Variables & Control Flow"),
            new TutorSourceDto("summary", "22222222-2222-2222-2222-222222222222", "Summary: Python Loops")
        };

        var isSolver = false;
        if (!string.IsNullOrWhiteSpace(body))
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("mode", out var modeProp) &&
                string.Equals(modeProp.GetString(), "solver", StringComparison.OrdinalIgnoreCase))
            {
                isSolver = true;
            }
        }

        var answer = RawTutorAnswerOverride is not null
            ? RawTutorAnswerOverride
            : ForceOutOfScope
                ? "That question is outside the Secondary 1 Computer Science curriculum."
                : isSolver
                    ? "Step 1: Identify the inputs your program needs to read.\nStep 2: Which arithmetic operation connects them? Try writing that line first and tell me what happens."
                    : "Break the loop into initialization, condition, and update steps so the condition eventually becomes False.";

        return JsonResponse(HttpStatusCode.OK, new
        {
            answer,
            sources,
            outOfScope = ForceOutOfScope
        });
    }

    private HttpResponseMessage BuildHintResponse(string? body)
    {
        if (ForceHintFailure)
        {
            return ErrorResponse(HttpStatusCode.ServiceUnavailable, ErrorCodes.AiUnavailable, "Forced hint failure.");
        }

        if (HintResponseOverride is not null)
        {
            return JsonResponse(HttpStatusCode.OK, HintResponseOverride);
        }

        var hintNumber = 1;
        if (!string.IsNullOrWhiteSpace(body))
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("hintNumber", out var hn) && hn.TryGetInt32(out var parsed))
            {
                hintNumber = parsed;
            }
        }

        var hintText = hintNumber switch
        {
            <= 1 => "Hint 1: Check how your inputs are converted before arithmetic operations.",
            _ => "Hint 2: Convert each input string with int(input()) and verify your output format matches."
        };

        return JsonResponse(HttpStatusCode.OK, new HintResponseDto(hintText));
    }

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T payload) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(payload, CodeBacJsonOptions.Default),
                Encoding.UTF8,
                "application/json")
        };

    private static HttpResponseMessage ErrorResponse(HttpStatusCode status, string code, string detail) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { title = code, status = (int)status, code, detail }, CodeBacJsonOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
}

