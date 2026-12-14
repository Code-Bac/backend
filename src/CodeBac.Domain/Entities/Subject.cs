using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Subject : SoftDeletableEntity
{
    public string TitleAr { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string? Description { get; set; }

    // Navigation
    public ICollection<Unit> Units { get; set; } = [];
}
