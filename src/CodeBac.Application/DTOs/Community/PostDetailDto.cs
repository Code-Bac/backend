using CodeBac.Application.Common;

namespace CodeBac.Application.DTOs.Community;

/// <summary>
/// Full community post with paginated answers (<c>GET /api/v1/community/posts/{id}</c>).
/// Answers are ordered with the best answer pinned first, then chronologically.
/// </summary>
public record PostDetailDto(
    Guid Id,
    string Title,
    string Content,
    Guid? LessonId,
    Guid AuthorId,
    string AuthorName,
    int AnswerCount,
    Guid? BestAnswerId,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    PagedResult<AnswerDto> Answers);

