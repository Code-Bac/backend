using System.ComponentModel.DataAnnotations;
using CodeBac.Application.Options;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class AssessmentOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Easy")]
    [InlineData("Hard")]
    public void QuizOptions_GetPoints_ReturnsConfiguredPointsPerQuestion(string? difficulty)
    {
        var opts = new QuizOptions { PointsPerQuestion = 7 };
        opts.GetPoints(difficulty).Should().Be(7);
    }

    [Fact]
    public void QuizOptions_Validate_AcceptsDefaultsAndRejectsInvalidBounds()
    {
        new QuizOptions().Validate(new ValidationContext(new object())).Should().BeEmpty();

        var nonPositive = new QuizOptions { PointsPerQuestion = 0 };
        nonPositive.Validate(new ValidationContext(nonPositive))
            .Should().Contain(r => r.MemberNames.Contains(nameof(QuizOptions.PointsPerQuestion)));

        var exactGrace = new QuizOptions { DurationMinutes = 10, GracePeriodMinutes = 10 };
        exactGrace.Validate(new ValidationContext(exactGrace)).Should().BeEmpty();

        var badGrace = new QuizOptions { DurationMinutes = 10, GracePeriodMinutes = 11 };
        badGrace.Validate(new ValidationContext(badGrace))
            .Should().Contain(r => r.MemberNames.Contains(nameof(QuizOptions.GracePeriodMinutes)));
    }

    [Theory]
    [InlineData(0.01, true)]
    [InlineData(0.40, true)]
    [InlineData(1.0, true)]
    [InlineData(0.0, false)]
    [InlineData(-0.1, false)]
    [InlineData(1.01, false)]
    public void WeakTopicOptions_Validate_EnforcesThresholdBounds(double threshold, bool expectedValid)
    {
        var opts = new WeakTopicOptions { ErrorRateThreshold = threshold };
        var results = opts.Validate(new ValidationContext(opts)).ToList();
        if (expectedValid)
        {
            results.Should().BeEmpty();
        }
        else
        {
            results.Should().Contain(r => r.MemberNames.Contains(nameof(WeakTopicOptions.ErrorRateThreshold)));
        }
    }
}

