namespace CodeBac.Application.DTOs.Glossary;

public record GlossaryTermDto(
    Guid Id,
    string TermAr,
    string TermEn,
    string DefinitionAr,
    string DefinitionEn
);

