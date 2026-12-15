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
}

