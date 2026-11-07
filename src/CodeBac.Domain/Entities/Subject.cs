using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Subject : BaseEntity, ISoftDeletable
{
    public string TitleAr { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsDeleted { get; set; }

    // Navigation
    public ICollection<Unit> Units { get; set; } = [];
}
