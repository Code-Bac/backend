using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class ExerciseTestCase : BaseEntity
{
    public Guid ExerciseId { get; set; }
    public string Input { get; set; } = string.Empty;
    public string ExpectedOutput { get; set; } = string.Empty;
    public bool IsHidden { get; set; }
    public int OrderIndex { get; set; }

    // Navigation
    public Exercise Exercise { get; set; } = null!;
}
