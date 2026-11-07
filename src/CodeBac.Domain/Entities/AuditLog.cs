using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class AuditLog : BaseEntity
{
    public Guid? UserId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }

    // Navigation
    public User? User { get; set; }
}
