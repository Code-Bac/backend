using CodeBac.Application.Common;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class ArabicTextNormalizerTests
{
    [Theory]
    [InlineData("مُعَلِّمٌ", "معلم")]
    [InlineData("كِتَابٌ", "كتاب")]
    [InlineData("السَّلَامُ عَلَيْكُمْ", "السلام عليكم")]
    public void Normalize_ShouldStripTashkeelAndDiacritics(string input, string expected)
    {
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("أحمد", "احمد")]
    [InlineData("إبراهيم", "ابراهيم")]
    [InlineData("آدم", "ادم")]
    [InlineData("ٱسم", "اسم")]
    public void Normalize_ShouldNormalizeHamzasToAlef(string input, string expected)
    {
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("مدرسة", "مدرسه")]
    [InlineData("برمجة", "برمجه")]
    public void Normalize_ShouldNormalizeTaaMarbutaToHaa(string input, string expected)
    {
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("علي", "علي")]
    [InlineData("منى", "مني")]
    [InlineData("إلى", "الي")]
    public void Normalize_ShouldNormalizeAlefMaksuraToYaa(string input, string expected)
    {
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be(expected);
    }

    [Fact]
    public void Normalize_ShouldStripTatweel()
    {
        var input = "بـــرنـــامـــج";
        var expected = "برنامج";
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Normalize_ShouldHandleNullOrWhitespace(string? input, string expected)
    {
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be(expected);
    }

    [Fact]
    public void Normalize_ShouldHandleComplexBilingualSentence()
    {
        var input = "  تَعَلُّم لُغَة Python فِي مَدْرَسَةِ الكُودِ!  ";
        var result = ArabicTextNormalizer.Normalize(input);
        result.Should().Be("تعلم لغه python في مدرسه الكود!");
    }
}

