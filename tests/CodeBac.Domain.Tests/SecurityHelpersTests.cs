using CodeBac.Application.Common;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class SecurityHelpersTests
{
    [Fact]
    public void SolutionLeakGuard_BlocksFencesIndentedBlocksAndNormalizedSolutions()
    {
        var solutions = new[] { "total = a + b\nprint(total)" };

        SolutionLeakGuard.ContainsBlockedSolution("```python\nprint(1)\n```", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("~~~python\nprint(1)\n~~~", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("Try this:\n    total = a + b\n    print(total)", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("Just write total=a+b print(total)", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("Try summing the two numbers before printing the output.", solutions).Should().BeFalse();
    }

    [Fact]
    public void SolutionLeakGuard_MatchesQuoteVariantsCaseInsensitively()
    {
        var solutions = new[] { "print(\"Hello World\")" };

        SolutionLeakGuard.ContainsBlockedSolution("Use PRINT('Hello World') to display it.", solutions).Should().BeTrue();
    }

    [Theory]
    [InlineData("MultipleChoice", true, "MultipleChoice")]
    [InlineData("mcq", true, "MultipleChoice")]
    [InlineData("TrueFalse", true, "TrueFalse")]
    [InlineData("true_false", true, "TrueFalse")]
    [InlineData("Essay", false, "MultipleChoice")]
    [InlineData("", false, "MultipleChoice")]
    public void QuestionTypes_TryNormalize_ValidatesCanonicalTypes(
        string raw,
        bool expectedValid,
        string expectedNormalized)
    {
        var ok = QuestionTypes.TryNormalize(raw, out var normalized);
        ok.Should().Be(expectedValid);
        normalized.Should().Be(expectedNormalized);
    }
}

