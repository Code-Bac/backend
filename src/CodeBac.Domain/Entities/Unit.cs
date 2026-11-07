using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Unit : BaseEntity, ISoftDeletable
{
    public Guid SubjectId { get; set; }
    public string TitleAr { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int OrderIndex { get; set; }
    public bool IsDeleted { get; set; }

    // Navigation
    public Subject Subject { get; set; } = null!;
    public ICollection<Lesson> Lessons { get; set; } = [];
}
