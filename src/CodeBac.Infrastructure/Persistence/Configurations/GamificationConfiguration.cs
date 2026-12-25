using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class BadgeConfiguration : IEntityTypeConfiguration<Badge>
{
    public void Configure(EntityTypeBuilder<Badge> e)
    {
        e.ToTable("BADGES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("badge_id");
        e.Property(x => x.Title).HasColumnName("title").IsRequired();
        e.Property(x => x.Description).HasColumnName("description").IsRequired();
        e.Property(x => x.Level).HasColumnName("level").HasConversion<string>();
        e.Property(x => x.PointsThreshold).HasColumnName("points_threshold");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
    }
}

public class StudentBadgeConfiguration : IEntityTypeConfiguration<StudentBadge>
{
    public void Configure(EntityTypeBuilder<StudentBadge> e)
    {
        e.ToTable("STUDENT_BADGES");
        e.HasKey(x => new { x.StudentId, x.BadgeId });
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.BadgeId).HasColumnName("badge_id");
        e.Property(x => x.EarnedAt).HasColumnName("earned_at");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Badge).WithMany(x => x.StudentBadges)
            .HasForeignKey(x => x.BadgeId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class PointsTransactionConfiguration : IEntityTypeConfiguration<PointsTransaction>
{
    public void Configure(EntityTypeBuilder<PointsTransaction> e)
    {
        e.ToTable("POINTS_TRANSACTIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("transaction_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.Points).HasColumnName("points");
        e.Property(x => x.Reason).HasColumnName("reason").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.StudentId, x.Reason })
            .IsUnique()
            .HasDatabaseName("UX_POINTS_TRANSACTIONS_student_reason");
        e.HasIndex(x => new { x.StudentId, x.CreatedAt })
            .HasDatabaseName("IX_POINTS_TRANSACTIONS_student_created");
        e.HasIndex(x => new { x.CreatedAt, x.StudentId })
            .HasDatabaseName("IX_POINTS_TRANSACTIONS_created_student");
    }
}

public class StreakConfiguration : IEntityTypeConfiguration<Streak>
{
    public void Configure(EntityTypeBuilder<Streak> e)
    {
        e.ToTable("STREAKS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("streak_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.HasIndex(x => x.StudentId).IsUnique();
        e.Property(x => x.CurrentStreak).HasColumnName("current_streak");
        e.Property(x => x.LongestStreak).HasColumnName("longest_streak");
        e.Property(x => x.LastLoginDate).HasColumnName("last_login_date");
        e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
    }
}
