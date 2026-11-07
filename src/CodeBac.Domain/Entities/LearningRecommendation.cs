using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class LearningRecommendation : BaseEntity
{
    public Guid StudentId { get; set; }
    public Guid LessonId { get; set; }
    public string Reason { get; set; } = string.Empty;

    // Navigation
    public User Student { get; set; } = null!;
    public Lesson Lesson { get; set; } = null!;
}
