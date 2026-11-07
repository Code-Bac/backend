using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class CommunityPost : BaseEntity
{
    public Guid UserId { get; set; }
    public Guid? LessonId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTime? UpdatedAt { get; set; }

    // Navigation
    public User User { get; set; } = null!;
    public Lesson? Lesson { get; set; }
    public ICollection<CommunityAnswer> Answers { get; set; } = [];
}
