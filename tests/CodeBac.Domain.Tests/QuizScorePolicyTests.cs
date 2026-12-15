using CodeBac.Application.Services;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class QuizScorePolicyTests
{
    [Fact]
    public void Evaluate_Highest_ImprovedAttemptBecomesCounted()
    {
        var result = QuizScorePolicyCalculator.Evaluate("Highest", [10m, 20m], 20m);

        result.ScorePolicy.Should().Be("Highest");
        result.CountedScore.Should().Be(20m);
        result.IsCurrentAttemptCounted.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_Highest_LowerRetakeDoesNotCount()
    {
        var result = QuizScorePolicyCalculator.Evaluate("Highest", [20m, 10m], 10m);

        result.ScorePolicy.Should().Be("Highest");
        result.CountedScore.Should().Be(20m);
        result.IsCurrentAttemptCounted.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_Latest_AlwaysUsesCurrentAttempt()
    {
        var result = QuizScorePolicyCalculator.Evaluate("Latest", [25m, 10m], 10m);

        result.ScorePolicy.Should().Be("Latest");
        result.CountedScore.Should().Be(10m);
        result.IsCurrentAttemptCounted.Should().BeTrue();
    }
}

