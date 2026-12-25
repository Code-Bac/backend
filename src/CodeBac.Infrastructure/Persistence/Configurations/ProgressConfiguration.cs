using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class ProgressConfiguration : IEntityTypeConfiguration<Progress>
{
    public void Configure(EntityTypeBuilder<Progress> e)
    {
        e.ToTable("PROGRESS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("progress_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
        e.Property(x => x.CompletionPercentage).HasColumnName("completion_percentage");
        e.Property(x => x.LastAccessedAt).HasColumnName("last_accessed_at");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Lesson).WithMany()
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.StudentId, x.LessonId })
            .IsUnique()
            .HasDatabaseName("UX_PROGRESS_student_lesson");
    }
}

public class LearningRecommendationConfiguration : IEntityTypeConfiguration<LearningRecommendation>
{
    public void Configure(EntityTypeBuilder<LearningRecommendation> e)
    {
        e.ToTable("LEARNING_RECOMMENDATIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("recommendation_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Reason).HasColumnName("reason").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Lesson).WithMany()
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.StudentId, x.LessonId })
            .IsUnique()
            .HasDatabaseName("UX_LEARNING_RECOMMENDATIONS_student_lesson");
        e.HasIndex(x => new { x.StudentId, x.CreatedAt })
            .HasDatabaseName("IX_LEARNING_RECOMMENDATIONS_student_created");
    }
}
