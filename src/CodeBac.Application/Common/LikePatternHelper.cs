namespace CodeBac.Application.Common;

/// <summary>
/// Escapes PostgreSQL LIKE/ILIKE metacharacters (<c>\</c>, <c>%</c>, <c>_</c>) when using <c>\</c> as the escape character.
/// </summary>
public static class LikePatternHelper
{
    public static string Escape(string input) =>
        input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}

