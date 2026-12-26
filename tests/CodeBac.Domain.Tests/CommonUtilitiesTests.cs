using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class CommonUtilitiesTests
{
    [Fact]
    public void PointsConstants_ProduceCanonicalReasonsAndValues()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var qId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        PointsConstants.ExerciseSolvedPoints.Should().Be(20);
        PointsConstants.LessonCompletionPoints.Should().Be(10);
        PointsConstants.ExerciseSolvedReason(id).Should().Be($"exercise:{id}");
        PointsConstants.LessonCompletionReason(id).Should().Be($"lesson:{id}");
        PointsConstants.QuizQuestionReason(id, qId).Should().Be($"quizq:{id}:{qId}");
    }

    [Fact]
    public void PagedResult_Paginate_SlicesAndComputesMetadata()
    {
        var source = Enumerable.Range(1, 5).ToList();

        var page1 = PagedResult.Paginate(source, page: 1, pageSize: 2);
        page1.Items.Should().Equal(1, 2);
        page1.TotalCount.Should().Be(5);
        page1.TotalPages.Should().Be(3);
        page1.HasPreviousPage.Should().BeFalse();
        page1.HasNextPage.Should().BeTrue();

        var page3 = PagedResult.Paginate(source, page: 3, pageSize: 2);
        page3.Items.Should().Equal(5);
        page3.HasPreviousPage.Should().BeTrue();
        page3.HasNextPage.Should().BeFalse();

        var empty = PagedResult.Paginate(source, page: 4, pageSize: 2);
        empty.Items.Should().BeEmpty();
        empty.TotalCount.Should().Be(5);
    }

    [Fact]
    public void PagedResult_ZeroPageSize_ReportsZeroTotalPages()
    {
        var result = new PagedResult<int> { Page = 1, PageSize = 0, TotalCount = 10 };
        result.TotalPages.Should().Be(0);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(-1, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(0, 101)]
    public void PagedResult_Validate_RejectsInvalidArguments(int page, int pageSize)
    {
        var act = () => PagedResult.Validate(page, pageSize);
        act.Should().Throw<ValidationAppException>();
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData(@"a\b", @"a\\b")]
    [InlineData("50%", @"50\%")]
    [InlineData("my_var", @"my\_var")]
    [InlineData(@"100%_test\", @"100\%\_test\\")]
    public void LikePatternHelper_EscapesMetacharacters(string input, string expected)
    {
        LikePatternHelper.Escape(input).Should().Be(expected);
    }

    [Fact]
    public void UtcDateTimeConverters_RoundTripInUtc()
    {
        var options = new JsonSerializerOptions();
        CodeBacJsonOptions.Configure(options);

        var unspecified = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Unspecified);
        var json = JsonSerializer.Serialize(unspecified, options);
        json.Should().Be("\"2026-06-15T10:30:00Z\"");

        var utc = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc);
        JsonSerializer.Serialize(utc, options).Should().Be("\"2026-06-15T10:30:00Z\"");

        var local = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Local);
        JsonSerializer.Serialize(local, options).Should().Be($"\"{local.ToUniversalTime():yyyy-MM-ddTHH:mm:ss}Z\"");

        var parsed = JsonSerializer.Deserialize<DateTime>(json, options);
        parsed.Kind.Should().Be(DateTimeKind.Utc);
        parsed.Should().Be(utc);

        var parsedUnspecified = JsonSerializer.Deserialize<DateTime>("\"2026-06-15T10:30:00\"", options);
        parsedUnspecified.Kind.Should().Be(DateTimeKind.Utc);

        var parsedWithOffset = JsonSerializer.Deserialize<DateTime>("\"2026-06-15T12:30:00+02:00\"", options);
        parsedWithOffset.Kind.Should().Be(DateTimeKind.Utc);
        parsedWithOffset.Should().Be(utc);

        var offset = new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromHours(2));
        var offsetJson = JsonSerializer.Serialize(offset, options);
        offsetJson.Should().Be("\"2026-06-15T10:30:00+00:00\"");

        var parsedOffset = JsonSerializer.Deserialize<DateTimeOffset>("\"2026-06-15T12:30:00+02:00\"", options);
        parsedOffset.Offset.Should().Be(TimeSpan.Zero);
        parsedOffset.Should().Be(new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("easy", "Easy")]
    [InlineData("  MEDIUM  ", "Medium")]
    [InlineData("Hard", "Hard")]
    [InlineData("  Advanced  ", "Advanced")]
    public void DifficultyNormalizer_NormalizesOrPreservesMissing(string? input, string? expected)
    {
        DifficultyNormalizer.NormalizeOptional(input).Should().Be(expected);
    }

    [Fact]
    public void AiServiceOptions_DefaultsAndEffectiveQuestionGenerationTimeout()
    {
        var opts = new CodeBac.Application.Options.AiServiceOptions();
        opts.TimeoutSeconds.Should().Be(80);
        opts.MaxRetryAttempts.Should().Be(0);
        opts.EffectiveQuestionGenerationTimeoutSeconds.Should().Be(150);

        opts.QuestionGenerationTimeoutSeconds = 120;
        opts.EffectiveQuestionGenerationTimeoutSeconds.Should().Be(120);
    }

    [Fact]
    public void CodeReviewFeedbackCodec_HandlesPlainTextAndStructuredRoundTrips()
    {
        var plain = new CodeReviewResponseDto("  Clear variable names.  ");
        var plainSerialized = CodeReviewFeedbackCodec.Serialize(plain);
        plainSerialized.Should().Be("Clear variable names.");

        var plainParsed = CodeReviewFeedbackCodec.Parse(plainSerialized);
        plainParsed.Should().NotBeNull();
        plainParsed!.Feedback.Should().Be("Clear variable names.");
        plainParsed.LooksCorrect.Should().BeNull();
        plainParsed.Suggestions.Should().BeNull();
        plainParsed.SyntaxError.Should().BeNull();

        var structured = new CodeReviewResponseDto(
            "Good solution overall.",
            LooksCorrect: true,
            Suggestions:
            [
                new CodeReviewSuggestionDto("Use f-string", "Cleaner output formatting.", "    print(f\"{total}\")\r\n"),
                new CodeReviewSuggestionDto("", "Should be dropped because title is empty.")
            ],
            SyntaxError: "  SyntaxError: expected ':'  ");

        var serialized = CodeReviewFeedbackCodec.Serialize(structured);
        serialized.Should().NotBeNull();
        serialized!.Should().StartWith("{");

        var parsed = CodeReviewFeedbackCodec.Parse(serialized);
        parsed.Should().NotBeNull();
        parsed!.Feedback.Should().Be("Good solution overall.");
        parsed.LooksCorrect.Should().BeTrue();
        parsed.SyntaxError.Should().Be("SyntaxError: expected ':'");
        parsed.Suggestions.Should().ContainSingle();
        parsed.Suggestions![0].Title.Should().Be("Use f-string");
        parsed.Suggestions[0].Why.Should().Be("Cleaner output formatting.");
        parsed.Suggestions[0].Example.Should().Be("    print(f\"{total}\")");

        // Malformed or non-envelope text starting with '{' falls back safely to plain text
        var malformed = "{not valid json";
        var malformedParsed = CodeReviewFeedbackCodec.Parse(malformed);
        malformedParsed!.Feedback.Should().Be(malformed);
        malformedParsed.LooksCorrect.Should().BeNull();
        malformedParsed.Suggestions.Should().BeNull();
        malformedParsed.SyntaxError.Should().BeNull();

        var nonEnvelope = "{\"other\":123}";
        var nonEnvelopeParsed = CodeReviewFeedbackCodec.Parse(nonEnvelope);
        nonEnvelopeParsed!.Feedback.Should().Be(nonEnvelope);
        nonEnvelopeParsed.LooksCorrect.Should().BeNull();

        CodeReviewFeedbackCodec.Serialize(new CodeReviewResponseDto("   ")).Should().BeNull();
        CodeReviewFeedbackCodec.Parse(null).Should().BeNull();
        CodeReviewFeedbackCodec.Parse("   ").Should().BeNull();
    }

    [Fact]
    public void SolutionLeakGuard_BlocksFencesAndLongNormalizedSolutions()
    {
        var solutions = new[] { "a = int(input())\nb = int(input())\nprint(a + b)", "print(1)" };

        SolutionLeakGuard.ContainsBlockedSolution("Try:\n```python\nprint(1)\n```", [])
            .Should().BeTrue("markdown code fences must always be blocked");

        SolutionLeakGuard.ContainsBlockedSolution(
            "You can write a = int(input())   b = int(input()) print(a + b) directly.",
            solutions)
            .Should().BeTrue("whitespace-normalized exact solution match >= 8 chars must be blocked");

        SolutionLeakGuard.ContainsBlockedSolution("Short check: print(1)", ["x = 1"])
            .Should().BeFalse("solutions shorter than 8 chars should be ignored");

        SolutionLeakGuard.ContainsBlockedSolution(
            "Think about how int(input()) converts strings before adding them.",
            solutions)
            .Should().BeFalse("conceptual hints without code fences or full solution should be allowed");
    }

    [Theory]
    [InlineData(null, QuestionTypes.MultipleChoice)]
    [InlineData("", QuestionTypes.MultipleChoice)]
    [InlineData("mcq", QuestionTypes.MultipleChoice)]
    [InlineData("MultipleChoice", QuestionTypes.MultipleChoice)]
    [InlineData("true_false", QuestionTypes.TrueFalse)]
    [InlineData("  TrueFalse  ", QuestionTypes.TrueFalse)]
    public void QuestionTypes_Normalize_ProducesCanonicalNames(string? input, string expected)
    {
        QuestionTypes.Normalize(input).Should().Be(expected);
    }
}
