using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class GlossaryTerm : SoftDeletableEntity
{
    public string TermAr { get; set; } = string.Empty;
    public string TermEn { get; set; } = string.Empty;
    public string DefinitionAr { get; set; } = string.Empty;
    public string DefinitionEn { get; set; } = string.Empty;
    public string TermArNormalized { get; set; } = string.Empty;
    public string DefinitionArNormalized { get; set; } = string.Empty;

    // Navigation
    public ICollection<LessonGlossaryTerm> LessonTerms { get; set; } = [];
}
