using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class AiInteraction : BaseEntity
{
    public Guid StudentId { get; set; }
    public Guid? LessonId { get; set; }
    public AiInteractionType InteractionType { get; set; } = AiInteractionType.Tutor;
    public string Prompt { get; set; } = string.Empty;
    public string Response { get; set; } = string.Empty;
    public string? SourcesJson { get; set; }
    public bool OutOfScope { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
    public Lesson? Lesson { get; set; }
}
