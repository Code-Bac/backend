using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class ExerciseSubmissionTests
{
    [Theory]
    [InlineData(SubmissionStatus.Completed, true, null, true)]
    [InlineData(SubmissionStatus.Completed, false, null, false)]
    [InlineData(SubmissionStatus.Completed, false, ExerciseSubmission.AiFeedbackPending, true)]
    [InlineData(SubmissionStatus.Completed, false, ExerciseSubmission.AiFeedbackProcessing, true)]
    [InlineData(SubmissionStatus.Completed, false, ExerciseSubmission.AiFeedbackUnavailable, false)]
    [InlineData(SubmissionStatus.Completed, false, "Good review", false)]
    [InlineData(SubmissionStatus.Failed, true, null, false)]
    [InlineData(SubmissionStatus.Failed, false, null, false)]
    [InlineData(SubmissionStatus.ExecutionError, false, null, false)]
    [InlineData(SubmissionStatus.Pending, false, null, false)]
    public void ShouldRequestAiReview_OnlyWhenCompletedAndEligible(
        SubmissionStatus status,
        bool isCorrect,
        string? aiFeedback,
        bool expected)
    {
        var submission = new ExerciseSubmission
        {
            Status = status,
            IsCorrect = isCorrect,
            AiFeedback = aiFeedback
        };

        submission.ShouldRequestAiReview().Should().Be(expected);
    }

    [Theory]
    [InlineData(ExerciseSubmission.AiFeedbackPending, "pending")]
    [InlineData(ExerciseSubmission.AiFeedbackProcessing, "pending")]
    [InlineData(ExerciseSubmission.AiFeedbackUnavailable, "unavailable")]
    [InlineData(null, "unavailable")]
    [InlineData("", "unavailable")]
    [InlineData("   ", "unavailable")]
    [InlineData("Great loop decomposition!", "available")]
    public void GetReviewState_MapsFeedbackValuesAccurately(string? feedback, string expected)
    {
        var submission = new ExerciseSubmission { AiFeedback = feedback };
        submission.GetReviewState().Should().Be(expected);
        ExerciseSubmission.GetReviewState(feedback).Should().Be(expected);
    }
}

