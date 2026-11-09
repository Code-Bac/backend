namespace CodeBac.Application.Interfaces;

public record TutorRequest(Guid StudentId, string Query, IEnumerable<string> WeakTopics, IEnumerable<string> RecentMessages);
public record TutorResponse(string Answer, IEnumerable<string> Citations);

public interface IAiService
{
    Task<TutorResponse> AskTutorAsync(TutorRequest request, CancellationToken ct = default);
    Task<string> GetCodeFeedbackAsync(string code, string exerciseDescription, CancellationToken ct = default);
}
