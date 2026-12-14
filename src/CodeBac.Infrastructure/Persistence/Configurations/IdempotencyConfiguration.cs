using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class IdempotencyConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> e)
    {
        e.ToTable("IDEMPOTENCY_RECORDS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("record_id");
        e.Property(x => x.Scope).HasColumnName("scope").HasMaxLength(256).IsRequired();
        e.Property(x => x.Key).HasColumnName("key").HasMaxLength(128).IsRequired();
        e.Property(x => x.RequestHash).HasColumnName("request_hash").HasMaxLength(64).IsRequired();
        e.Property(x => x.StatusCode).HasColumnName("status_code");
        e.Property(x => x.ResponseBody).HasColumnName("response_body").HasColumnType("text").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");

        e.HasIndex(x => new { x.Scope, x.Key })
            .IsUnique()
            .HasDatabaseName("UX_IDEMPOTENCY_RECORDS_scope_key");

        e.HasIndex(x => x.CreatedAt)
            .HasDatabaseName("IX_IDEMPOTENCY_RECORDS_created_at");
    }
}

