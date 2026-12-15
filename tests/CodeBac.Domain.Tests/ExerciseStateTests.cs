using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class ExerciseStateTests
{
    [Fact]
    public void DeriveState_NotStarted_WhenZeroAttempts()
    {
        var state = Exercise.DeriveState(Array.Empty<ExerciseSubmission>());
        state.Should().Be(ExerciseState.NotStarted);
        Exercise.IsSolutionUnlocked(state).Should().BeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void DeriveState_InProgress_WhenBetweenOneAndFourFailedAttempts(int count)
    {
        var submissions = Enumerable.Range(1, count)
            .Select(i => new ExerciseSubmission { AttemptNumber = i, IsCorrect = false })
            .ToList();

        var state = Exercise.DeriveState(submissions);
        state.Should().Be(ExerciseState.InProgress);
        Exercise.IsSolutionUnlocked(state).Should().BeFalse();
    }

    [Fact]
    public void DeriveState_Attempted_WhenFiveFailedAttempts()
    {
        var submissions = Enumerable.Range(1, 5)
            .Select(i => new ExerciseSubmission { AttemptNumber = i, IsCorrect = false })
            .ToList();

        var state = Exercise.DeriveState(submissions);
        state.Should().Be(ExerciseState.Attempted);
        Exercise.IsSolutionUnlocked(state).Should().BeTrue();
    }

    [Fact]
    public void DeriveState_Solved_IsImmutableAcrossLaterFailures()
    {
        var submissions = new[]
        {
            new ExerciseSubmission { AttemptNumber = 1, IsCorrect = true },
            new ExerciseSubmission { AttemptNumber = 2, IsCorrect = false },
            new ExerciseSubmission { AttemptNumber = 3, IsCorrect = false },
            new ExerciseSubmission { AttemptNumber = 4, IsCorrect = false },
            new ExerciseSubmission { AttemptNumber = 5, IsCorrect = false }
        };

        var state = Exercise.DeriveState(submissions);
        state.Should().Be(ExerciseState.Solved);
        Exercise.IsSolutionUnlocked(state).Should().BeTrue();
    }

    [Fact]
    public void DeriveState_IgnoresUnconsumedInfraOrPendingSubmissions()
    {
        var submissions = new[]
        {
            new ExerciseSubmission { AttemptNumber = null, Status = SubmissionStatus.Failed, IsCorrect = false },
            new ExerciseSubmission { AttemptNumber = null, Status = SubmissionStatus.ExecutionError, IsCorrect = false }
        };

        Exercise.DeriveState(submissions).Should().Be(ExerciseState.NotStarted);
    }
}

