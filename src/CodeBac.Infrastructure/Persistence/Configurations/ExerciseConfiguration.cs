using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class ExerciseConfiguration : IEntityTypeConfiguration<Exercise>
{
    public void Configure(EntityTypeBuilder<Exercise> e)
    {
        e.ToTable("EXERCISES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("exercise_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Title).HasColumnName("title").IsRequired();
        e.Property(x => x.Description).HasColumnName("description").IsRequired();
        e.Property(x => x.StarterCode).HasColumnName("starter_code");
        e.Property(x => x.SolutionCode).HasColumnName("solution_code").IsRequired();
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Lesson).WithMany(x => x.Exercises)
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.HasQueryFilter(x => !x.IsDeleted);
    }
}

public class ExerciseTestCaseConfiguration : IEntityTypeConfiguration<ExerciseTestCase>
{
    public void Configure(EntityTypeBuilder<ExerciseTestCase> e)
    {
        e.ToTable("EXERCISE_TEST_CASES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("test_case_id");
        e.Property(x => x.ExerciseId).HasColumnName("exercise_id");
        e.Property(x => x.Input).HasColumnName("input").IsRequired();
        e.Property(x => x.ExpectedOutput).HasColumnName("expected_output").IsRequired();
        e.Property(x => x.IsHidden).HasColumnName("is_hidden");
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Exercise).WithMany(x => x.TestCases)
            .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class HintConfiguration : IEntityTypeConfiguration<Hint>
{
    public void Configure(EntityTypeBuilder<Hint> e)
    {
        e.ToTable("HINTS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("hint_id");
        e.Property(x => x.ExerciseId).HasColumnName("exercise_id");
        e.Property(x => x.HintNumber).HasColumnName("hint_number");
        e.ToTable(t => t.HasCheckConstraint("CK_HINTS_hint_number", "hint_number IN (1, 2)"));
        e.Property(x => x.Content).HasColumnName("content").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Exercise).WithMany(x => x.Hints)
            .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class ExerciseSubmissionConfiguration : IEntityTypeConfiguration<ExerciseSubmission>
{
    public void Configure(EntityTypeBuilder<ExerciseSubmission> e)
    {
        e.ToTable("EXERCISE_SUBMISSIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("submission_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.ExerciseId).HasColumnName("exercise_id");
        e.Property(x => x.SubmittedCode).HasColumnName("submitted_code").IsRequired();
        e.Property(x => x.IsCorrect).HasColumnName("is_correct");
        e.Property(x => x.AiFeedback).HasColumnName("ai_feedback");
        e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
        e.HasIndex(x => new { x.StudentId, x.ExerciseId, x.SubmittedAt });
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Exercise).WithMany(x => x.Submissions)
            .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
    }
}
