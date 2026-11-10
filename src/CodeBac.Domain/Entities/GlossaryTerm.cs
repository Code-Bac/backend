using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class GlossaryTerm : BaseEntity, ISoftDeletable
{
    public string TermAr { get; set; } = string.Empty;
    public string TermEn { get; set; } = string.Empty;
    public string DefinitionAr { get; set; } = string.Empty;
    public string DefinitionEn { get; set; } = string.Empty;
    public string TermArNormalized { get; set; } = string.Empty;
    public string DefinitionArNormalized { get; set; } = string.Empty;
    public bool IsDeleted { get; set; }

    // Navigation
    public ICollection<LessonGlossaryTerm> LessonTerms { get; set; } = [];
}
