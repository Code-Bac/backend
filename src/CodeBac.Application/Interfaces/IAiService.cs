namespace CodeBac.Application.Interfaces;

public record TutorRequest(Guid StudentId, string Query, IEnumerable<string> WeakTopics, IEnumerable<string> RecentMessages);
public record TutorResponse(string Answer, IEnumerable<string> Citations);

public interface IAiService
{
    Task<TutorResponse> AskTutorAsync(TutorRequest request, CancellationToken ct = default);
    Task<string> GetCodeFeedbackAsync(string code, string exerciseDescription, CancellationToken ct = default);

    /// <summary>
    /// Generates draft questions for a lesson (admin pipeline, Task BE-18). Returns an
    /// empty list when the AI service is unreachable — the caller reports that to the admin.
    /// </summary>
    Task<IReadOnlyList<DTOs.Review.GeneratedQuestionDto>> GenerateQuestionsAsync(
        Guid lessonId, int count, string? difficulty, CancellationToken ct = default);
}
