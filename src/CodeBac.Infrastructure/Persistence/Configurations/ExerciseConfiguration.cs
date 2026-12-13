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
        e.Property(x => x.Difficulty).HasColumnName("difficulty").HasMaxLength(50);
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasIndex(x => x.LessonId)
            .HasDatabaseName("IX_EXERCISES_lesson_id");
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
        e.ToTable("EXERCISE_SUBMISSIONS", t =>
        {
            t.HasCheckConstraint("CK_EXERCISE_SUBMISSIONS_status", 
                "status IN ('Pending', 'Completed', 'TimedOut', 'Failed', 'ExecutionError')");
            t.HasCheckConstraint("CK_EXERCISE_SUBMISSIONS_attempt_number", 
                "attempt_number IS NULL OR (attempt_number >= 1 AND attempt_number <= 5)");
        });

        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("submission_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.ExerciseId).HasColumnName("exercise_id");
        e.Property(x => x.SubmittedCode).HasColumnName("submitted_code").IsRequired();
        e.Property(x => x.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();
        e.Property(x => x.AttemptNumber).HasColumnName("attempt_number");
        e.Property(x => x.IsCorrect).HasColumnName("is_correct");
        e.Property(x => x.AiFeedback).HasColumnName("ai_feedback");
        e.Property(x => x.LeaseToken).HasColumnName("lease_token");
        e.Property(x => x.LeaseUntil).HasColumnName("lease_until");
        e.Property(x => x.LeaseHeartbeatAt).HasColumnName("lease_heartbeat_at");
        e.Property(x => x.AiLeaseToken).HasColumnName("ai_lease_token");
        e.Property(x => x.AiLeaseUntil).HasColumnName("ai_lease_until");
        e.Property(x => x.AiRetryCount).HasColumnName("ai_retry_count").HasDefaultValue(0);
        e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");

        // Partial unique index: max 1 per student, exercise, attempt_number (when not null)
        e.HasIndex(x => new { x.StudentId, x.ExerciseId, x.AttemptNumber })
            .HasDatabaseName("UX_EXERCISE_SUBMISSIONS_student_exercise_attempt")
            .IsUnique()
            .HasFilter("attempt_number IS NOT NULL");

        // Partial recovery index: for pending executions
        e.HasIndex(x => new { x.Status, x.LeaseUntil })
            .HasDatabaseName("IX_EXERCISE_SUBMISSIONS_recovery")
            .HasFilter("status = 'Pending'");

        // Submission history lookups (newest first per student/exercise)
        e.HasIndex(x => new { x.StudentId, x.ExerciseId, x.SubmittedAt })
            .HasDatabaseName("IX_EXERCISE_SUBMISSIONS_student_exercise_submitted");

        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Exercise).WithMany(x => x.Submissions)
            .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
    }
}
