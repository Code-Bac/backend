using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Lesson : BaseEntity, ISoftDeletable
{
    public Guid UnitId { get; set; }
    public string TitleAr { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string? TextbookReference { get; set; }
    public int? EstimatedDuration { get; set; }
    public int OrderIndex { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? UpdatedAt { get; set; }

    // Navigation
    public Unit Unit { get; set; } = null!;
    public ICollection<LearningResource> Resources { get; set; } = [];
    public ICollection<LessonGlossaryTerm> GlossaryTerms { get; set; } = [];
    public ICollection<Summary> Summaries { get; set; } = [];
    public ICollection<Exercise> Exercises { get; set; } = [];
    public ICollection<Question> Questions { get; set; } = [];
}
