using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Hint : BaseEntity
{
    public Guid ExerciseId { get; set; }
    public int HintNumber { get; set; } // 1 or 2
    public string Content { get; set; } = string.Empty;

    // Navigation
    public Exercise Exercise { get; set; } = null!;
}
