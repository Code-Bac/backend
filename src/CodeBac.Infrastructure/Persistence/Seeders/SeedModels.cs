namespace CodeBac.Infrastructure.Persistence.Seeders;

// ── Seed content record models ─────────────────────────────────────
// Plain data records describing the authored curriculum; CurriculumSeeder
// translates them into domain entities with stable ids and normalized Arabic.

internal sealed record SeedSubject(
    string TitleAr,
    string TitleEn,
    string Description,
    SeedUnit[] Units);

internal sealed record SeedUnit(
    string TitleAr,
    string TitleEn,
    string Description,
    SeedLesson[] Lessons,
    SeedGlossaryTerm[] Glossary);

internal sealed record SeedLesson(
    string TitleAr,
    string TitleEn,
    string ContentMarkdown,
    SeedExercise[] Exercises,
    SeedQuestion[] Questions,
    string? TextbookReference = null,
    int? EstimatedDuration = null,
    string? AiLessonKey = null);

internal sealed record SeedExercise(
    string Title,
    string Description,
    string StarterCode,
    string SolutionCode,
    SeedTestCase[] TestCases,
    string Hint1,
    string Hint2,
    string? Difficulty = null);

internal sealed record SeedTestCase(
    string Input,
    string ExpectedOutput,
    bool IsHidden);

internal sealed record SeedQuestion(
    string Text,
    string Difficulty, // Easy | Medium | Hard
    string[] Options,
    int CorrectIndex,
    string Explanation,
    string? TextbookReference = null);

internal sealed record SeedGlossaryTerm(
    string TermAr,
    string TermEn,
    string DefinitionAr,
    string DefinitionEn);
