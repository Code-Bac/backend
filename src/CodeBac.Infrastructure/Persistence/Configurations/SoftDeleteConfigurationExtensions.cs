using CodeBac.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

internal static class SoftDeleteConfigurationExtensions
{
    /// <summary>
    /// Maps <c>is_deleted</c>, <c>deleted_at</c>, and <c>deleted_by</c> consistently and applies
    /// the global <c>!IsDeleted</c> query filter across all soft-deletable entities.
    /// </summary>
    public static void ConfigureSoftDelete<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class, ISoftDeletable
    {
        builder.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");
        builder.Property(x => x.DeletedBy).HasColumnName("deleted_by");
        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}

