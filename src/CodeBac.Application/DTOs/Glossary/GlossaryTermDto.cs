namespace CodeBac.Application.DTOs.Glossary;

public record GlossaryTermDto(
    Guid Id,
    string TermAr,
    string TermEn,
    string DefinitionAr,
    string DefinitionEn
);

/// <summary>Response of <c>GET /api/v1/glossary/{id}</c>.</summary>
public record GlossaryTermDetailDto(
    Guid Id,
    string TermAr,
    string TermEn,
    string DefinitionAr,
    string DefinitionEn,
    IReadOnlyList<Guid> LessonIds
);

