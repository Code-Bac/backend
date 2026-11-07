using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class Summary : BaseEntity, ISoftDeletable
{
    public Guid LessonId { get; set; }
    public SummaryScope Scope { get; set; }
    public string Content { get; set; } = string.Empty;
    public bool IsDeleted { get; set; }

    // Navigation
    public Lesson Lesson { get; set; } = null!;
}
