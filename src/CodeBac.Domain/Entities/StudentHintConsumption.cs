using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class StudentHintConsumption : BaseEntity
{
    public const int MaxHints = 2;

    public Guid StudentId { get; set; }
    public Guid ExerciseId { get; set; }
    public int HintNumber { get; set; } // 1 or 2
    public HintConsumptionStatus Status { get; set; } = HintConsumptionStatus.Pending;
    public DateTime? ConsumedAt { get; set; }
    public string? IdempotencyKey { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
    public Exercise Exercise { get; set; } = null!;
}

