using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class Progress : BaseEntity
{
    public Guid StudentId { get; set; }
    public Guid LessonId { get; set; }
    public ProgressStatus Status { get; set; } = ProgressStatus.NotStarted;
    public decimal CompletionPercentage { get; set; }
    public DateTime? LastAccessedAt { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
    public Lesson Lesson { get; set; } = null!;
}
