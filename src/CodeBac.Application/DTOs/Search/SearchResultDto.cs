namespace CodeBac.Application.DTOs.Search;

/// <summary>One active lesson matched by unified search.</summary>
public record SearchLessonHitDto(
    Guid Id,
    Guid UnitId,
    Guid SubjectId,
    string TitleAr,
    string TitleEn,
    string? Snippet);

/// <summary>One active glossary term matched by unified search.</summary>
public record SearchGlossaryHitDto(
    Guid Id,
    string TermAr,
    string TermEn,
    string DefinitionAr,
    string DefinitionEn);

/// <summary>One active coding exercise matched by unified search.</summary>
public record SearchExerciseHitDto(
    Guid Id,
    Guid LessonId,
    string Title,
    string Description,
    string? Difficulty);

/// <summary>
/// Grouped unified search response (<c>GET /api/v1/search</c>).
/// </summary>
public record SearchResultDto(
    string Query,
    int Limit,
    IReadOnlyList<SearchLessonHitDto> Lessons,
    IReadOnlyList<SearchGlossaryHitDto> GlossaryTerms,
    IReadOnlyList<SearchExerciseHitDto> Exercises,
    int TotalCount);

