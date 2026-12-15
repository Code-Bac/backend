namespace CodeBac.Application.DTOs.Curriculum;

/// <summary>
/// Response of <c>GET /api/v1/lessons/{id}/summary</c>: published summary cards for a lesson.
/// </summary>
public record LessonSummaryContentDto(
    Guid LessonId,
    string LessonTitleAr,
    string LessonTitleEn,
    IReadOnlyList<SummaryDto> Summaries
);

