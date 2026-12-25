using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class ContentRevisionConfiguration : IEntityTypeConfiguration<ContentRevision>
{
    public void Configure(EntityTypeBuilder<ContentRevision> e)
    {
        e.ToTable("CONTENT_REVISIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("revision_id");
        e.Property(x => x.EntityType).HasColumnName("content_type").IsRequired();
        e.Property(x => x.EntityId).HasColumnName("content_id").IsRequired(false);
        e.Property(x => x.RevisionNumber).HasColumnName("revision_number").HasDefaultValue(1);
        e.Property(x => x.ContentSnapshot).HasColumnName("content_data").IsRequired();
        e.Property(x => x.AuthorId).HasColumnName("created_by");
        e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Author).WithMany()
            .HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => new { x.Status, x.CreatedAt })
            .HasDatabaseName("IX_CONTENT_REVISIONS_status_created_at");
        e.HasIndex(x => new { x.EntityType, x.EntityId, x.RevisionNumber })
            .HasDatabaseName("IX_CONTENT_REVISIONS_type_entity_rev");
    }
}

public class ContentReviewConfiguration : IEntityTypeConfiguration<ContentReview>
{
    public void Configure(EntityTypeBuilder<ContentReview> e)
    {
        e.ToTable("CONTENT_REVIEWS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("review_id");
        e.Property(x => x.RevisionId).HasColumnName("revision_id");
        e.Property(x => x.ReviewerId).HasColumnName("reviewer_id");
        e.Property(x => x.Decision).HasColumnName("decision").HasConversion<string>();
        e.Property(x => x.Comments).HasColumnName("comments");
        e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
        e.HasOne(x => x.Revision).WithMany(x => x.Reviews)
            .HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Reviewer).WithMany()
            .HasForeignKey(x => x.ReviewerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> e)
    {
        e.ToTable("AUDIT_LOGS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("log_id");
        e.Property(x => x.UserId).HasColumnName("user_id");
        e.Property(x => x.Action).HasColumnName("action").IsRequired();
        e.Property(x => x.Details).HasColumnName("details");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.User).WithMany()
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
        e.HasIndex(x => new { x.CreatedAt, x.Id })
            .HasDatabaseName("IX_AUDIT_LOGS_created_at");
        e.HasIndex(x => new { x.Action, x.CreatedAt })
            .HasDatabaseName("IX_AUDIT_LOGS_action_created_at");
        e.HasIndex(x => new { x.UserId, x.CreatedAt })
            .HasDatabaseName("IX_AUDIT_LOGS_user_created_at");
    }
}

public class ContentReindexQueueConfiguration : IEntityTypeConfiguration<ContentReindexQueue>
{
    public void Configure(EntityTypeBuilder<ContentReindexQueue> e)
    {
        e.ToTable("CONTENT_REINDEX_QUEUE");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("reindex_id");
        e.Property(x => x.EntityType).HasColumnName("content_type").IsRequired();
        e.Property(x => x.EntityId).HasColumnName("content_id");
        e.Property(x => x.RevisionId).HasColumnName("revision_id");
        e.Property(x => x.Status).HasColumnName("status").IsRequired().HasDefaultValue("Pending");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.Property(x => x.ProcessedAt).HasColumnName("processed_at");
        e.Property(x => x.ErrorMessage).HasColumnName("error_message");

        e.HasOne(x => x.Revision).WithMany()
            .HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Cascade);

        e.HasIndex(x => x.RevisionId)
            .IsUnique()
            .HasDatabaseName("IX_CONTENT_REINDEX_QUEUE_revision_id");

        e.HasIndex(x => new { x.Status, x.CreatedAt })
            .HasDatabaseName("IX_CONTENT_REINDEX_QUEUE_status_created_at");
    }
}
