using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Exercise : BaseEntity, ISoftDeletable
{
    public Guid LessonId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? StarterCode { get; set; }
    public string SolutionCode { get; set; } = string.Empty;
    public string? Difficulty { get; set; }
    public int OrderIndex { get; set; }
    public bool IsDeleted { get; set; }

    // Navigation
    public Lesson Lesson { get; set; } = null!;
    public ICollection<ExerciseTestCase> TestCases { get; set; } = [];
    public ICollection<Hint> Hints { get; set; } = [];
    public ICollection<ExerciseSubmission> Submissions { get; set; } = [];
}
