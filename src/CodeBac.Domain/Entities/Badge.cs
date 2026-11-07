using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class Badge : BaseEntity
{
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public BadgeLevel Level { get; set; }
    public int PointsThreshold { get; set; }

    // Navigation
    public ICollection<StudentBadge> StudentBadges { get; set; } = [];
}
