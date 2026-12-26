using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class ExerciseSubmission : BaseEntity
{
    public const string AiFeedbackPending = "PENDING";
    public const string AiFeedbackProcessing = "PROCESSING";
    public const string AiFeedbackUnavailable = "FEEDBACK_UNAVAILABLE";
    public const int MaxAiRetries = 3;

    public Guid StudentId { get; set; }
    public Guid ExerciseId { get; set; }
    public string SubmittedCode { get; set; } = string.Empty;
    public SubmissionStatus Status { get; set; } = SubmissionStatus.Pending;
    public int? AttemptNumber { get; set; }
    public bool IsCorrect { get; set; }
    public string? AiFeedback { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public DateTime? LeaseHeartbeatAt { get; set; }
    public Guid? AiLeaseToken { get; set; }
    public DateTime? AiLeaseUntil { get; set; }
    public int AiRetryCount { get; set; } = 0;
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public User Student { get; set; } = null!;
    public Exercise Exercise { get; set; } = null!;

    public bool ShouldRequestAiReview() =>
        Status == SubmissionStatus.Completed
        && (IsCorrect || AiFeedback is AiFeedbackPending or AiFeedbackProcessing);

    public string GetReviewState() => GetReviewState(AiFeedback);

    public static string GetReviewState(string? aiFeedback) => aiFeedback switch
    {
        AiFeedbackPending or AiFeedbackProcessing => "pending",
        AiFeedbackUnavailable => "unavailable",
        _ when string.IsNullOrWhiteSpace(aiFeedback) => "unavailable",
        _ => "available"
    };
}
