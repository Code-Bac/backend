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

    [Theory]
    [InlineData(0, false, ExerciseState.NotStarted, false)]
    [InlineData(1, false, ExerciseState.InProgress, false)]
    [InlineData(4, false, ExerciseState.InProgress, false)]
    [InlineData(5, false, ExerciseState.Attempted, true)]
    [InlineData(6, false, ExerciseState.Attempted, true)]
    [InlineData(1, true, ExerciseState.Solved, true)]
    [InlineData(5, true, ExerciseState.Solved, true)]
    public void DeriveState_AttemptLimitBoundaries(
        int consumedAttempts,
        bool hasCorrect,
        ExerciseState expectedState,
        bool expectedUnlocked)
    {
        Exercise.MaxAttempts.Should().Be(5);
        var state = Exercise.DeriveState(consumedAttempts, hasCorrect);
        state.Should().Be(expectedState);
        Exercise.IsSolutionUnlocked(state).Should().Be(expectedUnlocked);
    }
}

