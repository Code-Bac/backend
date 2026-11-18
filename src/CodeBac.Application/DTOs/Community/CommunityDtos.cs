namespace CodeBac.Application.DTOs.Community;

/// <summary>
/// Row of <c>GET /api/v1/community/posts</c>. Includes the content so the list can
/// render without a separate detail call.
/// </summary>
public record PostSummaryDto(
    Guid Id,
    string Title,
    string Content,
    Guid? LessonId,
    Guid AuthorId,
    string AuthorName,
    int AnswerCount,
    Guid? BestAnswerId,
    DateTime CreatedAt);

/// <summary>Body returned by <c>POST /api/v1/community/posts</c>.</summary>
public record PostDto(
    Guid Id,
    string Title,
    string Content,
    Guid? LessonId,
    Guid AuthorId,
    DateTime CreatedAt);

/// <summary>Body returned by <c>POST /api/v1/community/posts/{id}/answers</c>.</summary>
public record AnswerDto(
    Guid Id,
    Guid PostId,
    Guid AuthorId,
    string AuthorName,
    string Content,
    bool IsBestAnswer,
    DateTime CreatedAt);

/// <summary>Body of <c>POST /api/v1/community/posts</c>.</summary>
public record CreatePostRequest(string? Title, string? Content, Guid? LessonId);

/// <summary>Body of <c>POST /api/v1/community/posts/{id}/answers</c>.</summary>
public record CreateAnswerRequest(string? Content);
