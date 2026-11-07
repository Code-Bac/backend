using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class LearningResource : BaseEntity, ISoftDeletable
{
    public Guid LessonId { get; set; }
    public string ResourceType { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? Caption { get; set; }
    public bool IsDeleted { get; set; }

    // Navigation
    public Lesson Lesson { get; set; } = null!;
}
