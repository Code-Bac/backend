using CodeBac.Application.Services;
using CodeBac.Domain.Enums;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class LessonCompletionCalculatorTests
{
    [Fact]
    public void Evaluate_AllSolved_CompletesAndAwardsBonus()
    {
        var result = LessonCompletionCalculator.Evaluate(
            [ExerciseState.Solved, ExerciseState.Solved]);

        result.Status.Should().Be(ProgressStatus.Completed);
        result.CompletionPercentage.Should().Be(100.0m);
        result.ShouldAwardLessonBonus.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_SomeSolvedSomeAttempted_CompletesWithoutBonus()
    {
        var result = LessonCompletionCalculator.Evaluate(
            [ExerciseState.Solved, ExerciseState.Attempted]);

        result.Status.Should().Be(ProgressStatus.Completed);
        result.CompletionPercentage.Should().Be(100.0m);
        result.ShouldAwardLessonBonus.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_AllAttempted_CompletesWithoutBonus()
    {
        var result = LessonCompletionCalculator.Evaluate(
            [ExerciseState.Attempted, ExerciseState.Attempted]);

        result.Status.Should().Be(ProgressStatus.Completed);
        result.CompletionPercentage.Should().Be(100.0m);
        result.ShouldAwardLessonBonus.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_UntouchedExercise_StaysInProgress()
    {
        var result = LessonCompletionCalculator.Evaluate(
            [ExerciseState.Attempted, ExerciseState.NotStarted]);

        result.Status.Should().Be(ProgressStatus.InProgress);
        result.CompletionPercentage.Should().Be(0.0m);
        result.ShouldAwardLessonBonus.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_FourOfFiveSolved_RoundsTo80Percent()
    {
        var result = LessonCompletionCalculator.Evaluate(
        [
            ExerciseState.Solved,
            ExerciseState.Solved,
            ExerciseState.Solved,
            ExerciseState.Solved,
            ExerciseState.InProgress
        ]);

        result.Status.Should().Be(ProgressStatus.InProgress);
        result.CompletionPercentage.Should().Be(80.0m);
        result.ShouldAwardLessonBonus.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_OneOfThreeSolved_RoundsToOneDecimal()
    {
        var result = LessonCompletionCalculator.Evaluate(
        [
            ExerciseState.Solved,
            ExerciseState.NotStarted,
            ExerciseState.InProgress
        ]);

        result.Status.Should().Be(ProgressStatus.InProgress);
        result.CompletionPercentage.Should().Be(33.3m);
        result.ShouldAwardLessonBonus.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_NoExercises_CompletesWithBonusEligibility()
    {
        var result = LessonCompletionCalculator.Evaluate([]);

        result.Status.Should().Be(ProgressStatus.Completed);
        result.CompletionPercentage.Should().Be(100.0m);
        result.ShouldAwardLessonBonus.Should().BeTrue();
    }
}

