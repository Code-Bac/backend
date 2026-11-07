using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class ExerciseSubmission : BaseEntity
{
    public Guid StudentId { get; set; }
    public Guid ExerciseId { get; set; }
    public string SubmittedCode { get; set; } = string.Empty;
    public bool IsCorrect { get; set; }
    public string? AiFeedback { get; set; }
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public User Student { get; set; } = null!;
    public Exercise Exercise { get; set; } = null!;
}
