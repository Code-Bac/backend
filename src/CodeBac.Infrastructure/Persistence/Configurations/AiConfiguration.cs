using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class AiInteractionConfiguration : IEntityTypeConfiguration<AiInteraction>
{
    public void Configure(EntityTypeBuilder<AiInteraction> e)
    {
        e.ToTable("AI_INTERACTIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("interaction_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Prompt).HasColumnName("prompt").IsRequired();
        e.Property(x => x.Response).HasColumnName("response").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Lesson).WithMany()
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.SetNull);
    }
}
