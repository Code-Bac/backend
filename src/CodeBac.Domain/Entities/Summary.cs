using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class Summary : SoftDeletableEntity
{
    public Guid LessonId { get; set; }
    public SummaryScope Scope { get; set; }
    public string Content { get; set; } = string.Empty;

    // Navigation
    public Lesson Lesson { get; set; } = null!;
}
