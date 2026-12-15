using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class HintConfiguration : IEntityTypeConfiguration<Hint>
{
    public void Configure(EntityTypeBuilder<Hint> e)
    {
        e.ToTable("HINTS", t =>
            t.HasCheckConstraint("CK_HINTS_hint_number", "hint_number IN (1, 2)"));
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("hint_id");
        e.Property(x => x.ExerciseId).HasColumnName("exercise_id");
        e.Property(x => x.HintNumber).HasColumnName("hint_number");
        e.Property(x => x.Content).HasColumnName("content").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Exercise).WithMany(x => x.Hints)
            .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class StudentHintConsumptionConfiguration : IEntityTypeConfiguration<StudentHintConsumption>
{
    public void Configure(EntityTypeBuilder<StudentHintConsumption> e)
    {
        e.ToTable("STUDENT_HINT_CONSUMPTIONS", t =>
        {
            t.HasCheckConstraint("CK_STUDENT_HINT_CONSUMPTIONS_hint_number", "hint_number IN (1, 2)");
            t.HasCheckConstraint("CK_STUDENT_HINT_CONSUMPTIONS_status", "status IN ('Pending', 'Consumed', 'Refunded')");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("consumption_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.ExerciseId).HasColumnName("exercise_id");
        e.Property(x => x.HintNumber).HasColumnName("hint_number");
        e.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.ConsumedAt).HasColumnName("consumed_at");
        e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
        e.Property(x => x.CreatedAt).HasColumnName("created_at");

        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Exercise).WithMany()
            .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);

        e.HasIndex(x => new { x.StudentId, x.ExerciseId, x.HintNumber })
            .IsUnique()
            .HasFilter("status IN ('Pending', 'Consumed')")
            .HasDatabaseName("UX_STUDENT_HINT_CONSUMPTIONS_active_slot");
    }
}

