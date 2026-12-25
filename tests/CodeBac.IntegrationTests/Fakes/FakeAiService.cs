using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;

namespace CodeBac.IntegrationTests.Fakes;

/// <summary>
/// Deterministic in-process <see cref="IAiService"/> fake reusable across unit and integration tests.
/// </summary>
public sealed class FakeAiService : IAiService
{
    public bool ForceOutOfScope { get; set; }
    public bool ForceHintFailure { get; set; }
    public bool ForceCodeReviewFailure { get; set; }
    public bool ForceSummaryFailure { get; set; }
    public IReadOnlyList<GeneratedQuestionDto>? GeneratedQuestionsOverride { get; set; }
    public HintResponseDto? HintResponseOverride { get; set; }
    public HintRequestDto? LastHintRequest { get; private set; }

    public Task<TutorResponseDto> AskTutorAsync(TutorRequestDto request, CancellationToken ct = default)
    {
        IReadOnlyList<TutorSourceDto> sources =
        [
            new TutorSourceDto("lesson", "11111111-1111-1111-1111-111111111111", "Lesson 1: Variables & Control Flow"),
            new TutorSourceDto("summary", "22222222-2222-2222-2222-222222222222", "Summary: Python Loops")
        ];

        var answer = ForceOutOfScope
            ? "That question is outside the Secondary 1 Computer Science curriculum."
            : request.Mode == TutorModes.Solver
                ? "Step 1: Identify the inputs your program needs to read.\nStep 2: Which arithmetic operation connects them? Try writing that line first and tell me what happens."
                : "Break the loop into initialization, condition, and update steps so the condition eventually becomes False.";

        return Task.FromResult(new TutorResponseDto(
            answer,
            sources.Select(s => s.Title).ToList(),
            sources,
            ForceOutOfScope,
            request.Mode));
    }

    public Task<IndexedLessonsResponseDto> GetIndexedLessonsAsync(CancellationToken ct = default) =>
        Task.FromResult(new IndexedLessonsResponseDto([
            new IndexedLessonDto("11111111-1111-1111-1111-111111111111", "Variables & Types", "Python Fundamentals"),
            new IndexedLessonDto("22222222-2222-2222-2222-222222222222", "While Loops", "Control Flow")
        ]));

    public Task<CodeReviewResponseDto> ReviewCodeAsync(CodeReviewRequestDto request, CancellationToken ct = default)
    {
        if (ForceCodeReviewFailure)
        {
            throw new ServiceUnavailableException("Forced code review failure.", ErrorCodes.AiFeedbackUnavailable);
        }

        return Task.FromResult(new CodeReviewResponseDto(
            "Good structure: input parsing is concise and avoids redundant variables."));
    }

    public Task<HintResponseDto> GetHintAsync(HintRequestDto request, CancellationToken ct = default)
    {
        LastHintRequest = request;
        if (ForceHintFailure)
        {
            throw new ServiceUnavailableException("Forced hint failure.", ErrorCodes.AiUnavailable);
        }

        if (HintResponseOverride is not null)
        {
            return Task.FromResult(HintResponseOverride);
        }

        var hint = request.HintNumber <= 1
            ? "Hint 1: Check how your inputs are converted before arithmetic operations."
            : "Hint 2: Convert each input string with int(input()) and verify your output format matches.";

        return Task.FromResult(new HintResponseDto(hint, IsFallback: false));
    }

    public Task<IReadOnlyList<GeneratedQuestionDto>> GenerateQuestionsAsync(
        GenerateQuestionsRequestDto request, CancellationToken ct = default)
    {
        if (GeneratedQuestionsOverride is not null)
        {
            return Task.FromResult(GeneratedQuestionsOverride);
        }

        IReadOnlyList<GeneratedQuestionDto> drafts =
        [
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
        ];

        return Task.FromResult(drafts);
    }

    public Task<SummarizeLessonResponseDto> SummarizeLessonAsync(
        SummarizeLessonRequestDto request, CancellationToken ct = default)
    {
        if (ForceSummaryFailure)
        {
            throw new ServiceUnavailableException("Forced summary failure.", ErrorCodes.AiUnavailable);
        }

        return Task.FromResult(new SummarizeLessonResponseDto(
            request.LessonTitle,
            "ملخص تجريبي للدرس.",
            ["نقطة رئيسية 1", "نقطة رئيسية 2"],
            [new SummaryConceptDto("خوارزمية", "مجموعة من الخطوات المرتبة لحل مشكلة.")]));
    }

    public Task<IndexContentResponseDto> IndexContentAsync(IndexContentRequestDto request, CancellationToken ct = default) =>
        Task.FromResult(new IndexContentResponseDto(3));

    public Task<AiHealthResponseDto> CheckHealthAsync(CancellationToken ct = default) =>
        Task.FromResult(new AiHealthResponseDto(true));
}

