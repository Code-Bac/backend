using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class QuestionConfiguration : IEntityTypeConfiguration<Question>
{
    public void Configure(EntityTypeBuilder<Question> e)
    {
        e.ToTable("QUESTIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("question_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.QuestionText).HasColumnName("question_text").IsRequired();
        e.Property(x => x.QuestionType).HasColumnName("question_type").IsRequired();
        e.Property(x => x.Difficulty).HasColumnName("difficulty").IsRequired();
        e.Property(x => x.Explanation).HasColumnName("explanation");
        e.Property(x => x.TextbookReference).HasColumnName("textbook_reference").HasMaxLength(200);
        e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasIndex(x => x.LessonId)
            .HasDatabaseName("IX_QUESTIONS_lesson_id");
        e.HasOne(x => x.Lesson).WithMany(x => x.Questions)
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.HasQueryFilter(x => !x.IsDeleted);
    }
}

public class AnswerOptionConfiguration : IEntityTypeConfiguration<AnswerOption>
{
    public void Configure(EntityTypeBuilder<AnswerOption> e)
    {
        e.ToTable("ANSWER_OPTIONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("option_id");
        e.Property(x => x.QuestionId).HasColumnName("question_id");
        e.Property(x => x.OptionText).HasColumnName("option_text").IsRequired();
        e.Property(x => x.IsCorrect).HasColumnName("is_correct");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Question).WithMany(x => x.Options)
            .HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class QuizConfiguration : IEntityTypeConfiguration<Quiz>
{
    public void Configure(EntityTypeBuilder<Quiz> e)
    {
        e.ToTable("QUIZZES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("quiz_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Title).HasColumnName("title").IsRequired();
        e.Property(x => x.MaxAttempts).HasColumnName("max_attempts");
        e.Property(x => x.ScorePolicy).HasColumnName("score_policy");
        e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Lesson).WithMany()
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.HasQueryFilter(x => !x.IsDeleted);
    }
}

public class QuizQuestionConfiguration : IEntityTypeConfiguration<QuizQuestion>
{
    public void Configure(EntityTypeBuilder<QuizQuestion> e)
    {
        e.ToTable("QUIZ_QUESTIONS");
        e.HasKey(x => new { x.QuizId, x.QuestionId });
        e.Property(x => x.QuizId).HasColumnName("quiz_id");
        e.Property(x => x.QuestionId).HasColumnName("question_id");
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.HasOne(x => x.Quiz).WithMany(x => x.QuizQuestions)
            .HasForeignKey(x => x.QuizId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Question).WithMany(x => x.QuizQuestions)
            .HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class QuizAttemptConfiguration : IEntityTypeConfiguration<QuizAttempt>
{
    public void Configure(EntityTypeBuilder<QuizAttempt> e)
    {
        e.ToTable("QUIZ_ATTEMPTS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("attempt_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.QuizId).HasColumnName("quiz_id");
        e.Property(x => x.Score).HasColumnName("score");
        e.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.AttemptNumber).HasColumnName("attempt_number");
        e.Property(x => x.MaxScore).HasColumnName("max_score");
        e.Property(x => x.StartedAt).HasColumnName("started_at");
        e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
        e.HasIndex(x => new { x.StudentId, x.QuizId, x.SubmittedAt });
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Quiz).WithMany(x => x.Attempts)
            .HasForeignKey(x => x.QuizId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class QuizAnswerConfiguration : IEntityTypeConfiguration<QuizAnswer>
{
    public void Configure(EntityTypeBuilder<QuizAnswer> e)
    {
        e.ToTable("QUIZ_ANSWERS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("quiz_answer_id");
        e.Property(x => x.AttemptId).HasColumnName("attempt_id");
        e.Property(x => x.QuestionId).HasColumnName("question_id");
        e.Property(x => x.SelectedOptionId).HasColumnName("selected_option_id");
        e.Property(x => x.IsCorrect).HasColumnName("is_correct");
        e.HasIndex(x => new { x.AttemptId, x.QuestionId })
            .HasDatabaseName("UX_QUIZ_ANSWERS_attempt_question")
            .IsUnique();
        e.HasOne(x => x.Attempt).WithMany(x => x.Answers)
            .HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Question).WithMany()
            .HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.SelectedOption).WithMany()
            .HasForeignKey(x => x.SelectedOptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class MockExamConfiguration : IEntityTypeConfiguration<MockExam>
{
    public void Configure(EntityTypeBuilder<MockExam> e)
    {
        e.ToTable("MOCK_EXAMS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("exam_id");
        e.Property(x => x.SubjectId).HasColumnName("subject_id");
        e.Property(x => x.Title).HasColumnName("title").IsRequired();
        e.Property(x => x.DurationMinutes).HasColumnName("duration_minutes");
        e.Property(x => x.MaxAttempts).HasColumnName("max_attempts");
        e.Property(x => x.ScorePolicy).HasColumnName("score_policy");
        e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Subject).WithMany()
            .HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);
        e.HasQueryFilter(x => !x.IsDeleted);
    }
}

public class MockExamQuestionConfiguration : IEntityTypeConfiguration<MockExamQuestion>
{
    public void Configure(EntityTypeBuilder<MockExamQuestion> e)
    {
        e.ToTable("MOCK_EXAM_QUESTIONS");
        e.HasKey(x => new { x.ExamId, x.QuestionId });
        e.Property(x => x.ExamId).HasColumnName("exam_id");
        e.Property(x => x.QuestionId).HasColumnName("question_id");
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.HasOne(x => x.Exam).WithMany(x => x.Questions)
            .HasForeignKey(x => x.ExamId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Question).WithMany(x => x.MockExamQuestions)
            .HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class MockExamAttemptConfiguration : IEntityTypeConfiguration<MockExamAttempt>
{
    public void Configure(EntityTypeBuilder<MockExamAttempt> e)
    {
        e.ToTable("MOCK_EXAM_ATTEMPTS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("attempt_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.ExamId).HasColumnName("exam_id");
        e.Property(x => x.Score).HasColumnName("score");
        e.Property(x => x.StartedAt).HasColumnName("started_at");
        e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
        e.HasIndex(x => new { x.StudentId, x.ExamId, x.SubmittedAt });
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Exam).WithMany(x => x.Attempts)
            .HasForeignKey(x => x.ExamId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class MockExamAnswerConfiguration : IEntityTypeConfiguration<MockExamAnswer>
{
    public void Configure(EntityTypeBuilder<MockExamAnswer> e)
    {
        e.ToTable("MOCK_EXAM_ANSWERS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("exam_answer_id");
        e.Property(x => x.AttemptId).HasColumnName("attempt_id");
        e.Property(x => x.QuestionId).HasColumnName("question_id");
        e.Property(x => x.SelectedOptionId).HasColumnName("selected_option_id");
        e.Property(x => x.IsCorrect).HasColumnName("is_correct");
        e.HasOne(x => x.Attempt).WithMany(x => x.Answers)
            .HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Question).WithMany()
            .HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.SelectedOption).WithMany()
            .HasForeignKey(x => x.SelectedOptionId).OnDelete(DeleteBehavior.Restrict);
    }
}
