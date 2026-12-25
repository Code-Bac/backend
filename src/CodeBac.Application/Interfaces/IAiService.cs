using CodeBac.Application.DTOs.Ai;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Typed client contract for <c>codebac-ai</c> (RAG Tutor + internal AI proxy calls, §15.7).
/// Personalization and recommendations are backend-owned (<see cref="IWeakTopicService"/>) and
/// are intentionally excluded from this contract.
/// </summary>
public interface IAiService
{
    Task<TutorResponseDto> AskTutorAsync(TutorRequestDto request, CancellationToken ct = default);
    Task<IndexedLessonsResponseDto> GetIndexedLessonsAsync(CancellationToken ct = default);
    Task<CodeReviewResponseDto> ReviewCodeAsync(CodeReviewRequestDto request, CancellationToken ct = default);
    Task<HintResponseDto> GetHintAsync(HintRequestDto request, CancellationToken ct = default);
    Task<IReadOnlyList<GeneratedQuestionDto>> GenerateQuestionsAsync(GenerateQuestionsRequestDto request, CancellationToken ct = default);
    Task<SummarizeLessonResponseDto> SummarizeLessonAsync(SummarizeLessonRequestDto request, CancellationToken ct = default);
    Task<IndexContentResponseDto> IndexContentAsync(IndexContentRequestDto request, CancellationToken ct = default);
    Task<AiHealthResponseDto> CheckHealthAsync(CancellationToken ct = default);
}
