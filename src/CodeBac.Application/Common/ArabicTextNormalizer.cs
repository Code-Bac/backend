using System.Text;
using System.Text.RegularExpressions;

namespace CodeBac.Application.Common;

public static partial class ArabicTextNormalizer
{
    // Tashkeel / Diacritics regex: Fatha, Damma, Kasra, Sukun, Shadda, Tanween, etc. (\u064B - \u0652, \u0670)
    [GeneratedRegex(@"[\u064B-\u0652\u0670]")]
    private static partial Regex TashkeelRegex();

    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        // 1. Remove Tashkeel / Diacritics
        var text = TashkeelRegex().Replace(input, string.Empty);

        // 2. Remove Tatweel / Kashida (\u0640)
        text = text.Replace("\u0640", string.Empty);

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                // Normalize Hamzas (أ, إ, آ -> ا)
                case '\u0622': // آ
                case '\u0623': // أ
                case '\u0625': // إ
                case '\u0671': // ٱ
                    sb.Append('\u0627'); // ا
                    break;

                // Normalize Taa Marbuta (ة -> ه)
                case '\u0629': // ة
                    sb.Append('\u0647'); // ه
                    break;

                // Normalize Alef Maksura (ى -> ي)
                case '\u0649': // ى
                    sb.Append('\u064A'); // ي
                    break;

                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString().Trim().ToLowerInvariant();
    }
}

