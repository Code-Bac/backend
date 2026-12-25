using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class ExerciseSubmissionTests
{
    [Theory]
    [InlineData(SubmissionStatus.Completed, true, true)]
    [InlineData(SubmissionStatus.Completed, false, false)]
    [InlineData(SubmissionStatus.Failed, true, false)]
    [InlineData(SubmissionStatus.Failed, false, false)]
    [InlineData(SubmissionStatus.ExecutionError, false, false)]
    [InlineData(SubmissionStatus.Pending, false, false)]
    public void ShouldRequestAiReview_OnlyWhenCompletedAndCorrect(
        SubmissionStatus status,
        bool isCorrect,
        bool expected)
    {
        var submission = new ExerciseSubmission
        {
            Status = status,
            IsCorrect = isCorrect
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

