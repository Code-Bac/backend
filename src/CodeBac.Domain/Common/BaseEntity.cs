namespace CodeBac.Domain.Common;

public abstract class BaseEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Base class for content and assessment entities that support soft deletion and restore.
/// </summary>
public abstract class SoftDeletableEntity : BaseEntity, ISoftDeletable
{
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public void MarkDeleted(Guid? deletedBy, DateTime? deletedAt = null)
    {
        IsDeleted = true;
        DeletedAt ??= deletedAt ?? DateTime.UtcNow;
        DeletedBy ??= deletedBy;
    }

    public void Restore()
    {
        IsDeleted = false;
        DeletedAt = null;
        DeletedBy = null;
    }
}
