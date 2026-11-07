using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using CodeBac.Infrastructure.Identity;

namespace CodeBac.Infrastructure.Persistence;

public class CodeBacDbContext : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>
{
    public CodeBacDbContext(DbContextOptions<CodeBacDbContext> options) : base(options) { }

    // Cluster 1
    public new DbSet<User> Users => Set<User>();
    public DbSet<StudentProfile> StudentProfiles => Set<StudentProfile>();
    public DbSet<ParentLinkingCode> ParentLinkingCodes => Set<ParentLinkingCode>();
    public DbSet<ParentStudentRelationship> ParentStudentRelationships => Set<ParentStudentRelationship>();

    // Cluster 2
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Lesson> Lessons => Set<Lesson>();
    public DbSet<LearningResource> LearningResources => Set<LearningResource>();
    public DbSet<GlossaryTerm> GlossaryTerms => Set<GlossaryTerm>();
    public DbSet<LessonGlossaryTerm> LessonGlossaryTerms => Set<LessonGlossaryTerm>();
    public DbSet<Summary> Summaries => Set<Summary>();

    // Cluster 3
    public DbSet<Exercise> Exercises => Set<Exercise>();
    public DbSet<ExerciseTestCase> ExerciseTestCases => Set<ExerciseTestCase>();
    public DbSet<Hint> Hints => Set<Hint>();
    public DbSet<ExerciseSubmission> ExerciseSubmissions => Set<ExerciseSubmission>();

    // Cluster 4
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<AnswerOption> AnswerOptions => Set<AnswerOption>();
    public DbSet<Quiz> Quizzes => Set<Quiz>();
    public DbSet<QuizQuestion> QuizQuestions => Set<QuizQuestion>();
    public DbSet<QuizAttempt> QuizAttempts => Set<QuizAttempt>();
    public DbSet<QuizAnswer> QuizAnswers => Set<QuizAnswer>();
    public DbSet<MockExam> MockExams => Set<MockExam>();
    public DbSet<MockExamQuestion> MockExamQuestions => Set<MockExamQuestion>();
    public DbSet<MockExamAttempt> MockExamAttempts => Set<MockExamAttempt>();
    public DbSet<MockExamAnswer> MockExamAnswers => Set<MockExamAnswer>();

    // Cluster 5
    public DbSet<Progress> Progresses => Set<Progress>();
    public DbSet<LearningRecommendation> LearningRecommendations => Set<LearningRecommendation>();

    // Cluster 6
    public DbSet<Badge> Badges => Set<Badge>();
    public DbSet<StudentBadge> StudentBadges => Set<StudentBadge>();
    public DbSet<PointsTransaction> PointsTransactions => Set<PointsTransaction>();
    public DbSet<Streak> Streaks => Set<Streak>();

    // Cluster 7
    public DbSet<CommunityPost> CommunityPosts => Set<CommunityPost>();
    public DbSet<CommunityAnswer> CommunityAnswers => Set<CommunityAnswer>();

    // Cluster 8
    public DbSet<AiInteraction> AiInteractions => Set<AiInteraction>();

    // Cluster 9
    public DbSet<ContentRevision> ContentRevisions => Set<ContentRevision>();
    public DbSet<ContentReview> ContentReviews => Set<ContentReview>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    // Infrastructure
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        base.OnModelCreating(modelBuilder);

        // ── Cluster 1 ──────────────────────────────────────────────
        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("USERS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("user_id");
            e.Property(x => x.FullName).HasColumnName("full_name").IsRequired();
            e.Property(x => x.Email).HasColumnName("email").IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Gender).HasColumnName("gender").HasConversion<string>();
            e.Property(x => x.Role).HasColumnName("role").HasConversion<string>();
            e.Property(x => x.EmailVerified).HasColumnName("email_verified");
            e.Property(x => x.IsActive).HasColumnName("is_active");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");

            e.HasOne(x => x.StudentProfile).WithOne(x => x.Student)
                .HasForeignKey<StudentProfile>(x => x.StudentId);
            e.HasMany(x => x.ParentRelationships).WithOne(x => x.Parent)
                .HasForeignKey(x => x.ParentId);
            e.HasMany(x => x.StudentRelationships).WithOne(x => x.Student)
                .HasForeignKey(x => x.StudentId);
            e.HasMany(x => x.RefreshTokens).WithOne(x => x.User)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StudentProfile>(e =>
        {
            e.ToTable("STUDENT_PROFILES");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("student_profile_id");
            e.Property(x => x.StudentId).HasColumnName("student_id");
            e.Property(x => x.TotalPoints).HasColumnName("total_points");
            e.Property(x => x.LeaderboardOptIn).HasColumnName("leaderboard_opt_in");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<ParentLinkingCode>(e =>
        {
            e.ToTable("PARENT_LINKING_CODES");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("code_id");
            e.Property(x => x.StudentId).HasColumnName("student_id");
            e.Property(x => x.Code).HasColumnName("code").IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.IsUsed).HasColumnName("is_used");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UsedAt).HasColumnName("used_at");
            e.HasOne(x => x.Student).WithMany()
                .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ParentStudentRelationship>(e =>
        {
            e.ToTable("PARENT_STUDENT_RELATIONSHIPS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("relationship_id");
            e.Property(x => x.ParentId).HasColumnName("parent_id");
            e.Property(x => x.StudentId).HasColumnName("student_id");
            e.HasIndex(x => x.StudentId).IsUnique();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        // ── Cluster 2 ──────────────────────────────────────────────
        modelBuilder.Entity<Subject>(e =>
        {
            e.ToTable("SUBJECTS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("subject_id");
            e.Property(x => x.TitleAr).HasColumnName("title_ar").IsRequired();
            e.Property(x => x.TitleEn).HasColumnName("title_en").IsRequired();
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<Unit>(e =>
        {
            e.ToTable("UNITS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("unit_id");
            e.Property(x => x.SubjectId).HasColumnName("subject_id");
            e.Property(x => x.TitleAr).HasColumnName("title_ar").IsRequired();
            e.Property(x => x.TitleEn).HasColumnName("title_en").IsRequired();
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.OrderIndex).HasColumnName("order_index");
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.Subject).WithMany(x => x.Units)
                .HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<Lesson>(e =>
        {
            e.ToTable("LESSONS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("lesson_id");
            e.Property(x => x.UnitId).HasColumnName("unit_id");
            e.Property(x => x.TitleAr).HasColumnName("title_ar").IsRequired();
            e.Property(x => x.TitleEn).HasColumnName("title_en").IsRequired();
            e.Property(x => x.Content).HasColumnName("content");
            e.Property(x => x.OrderIndex).HasColumnName("order_index");
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(x => x.Unit).WithMany(x => x.Lessons)
                .HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<LearningResource>(e =>
        {
            e.ToTable("LEARNING_RESOURCES");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("resource_id");
            e.Property(x => x.LessonId).HasColumnName("lesson_id");
            e.Property(x => x.ResourceType).HasColumnName("resource_type").IsRequired();
            e.Property(x => x.Url).HasColumnName("url").IsRequired();
            e.Property(x => x.Caption).HasColumnName("caption");
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.Lesson).WithMany(x => x.Resources)
                .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<GlossaryTerm>(e =>
        {
            e.ToTable("GLOSSARY_TERMS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("term_id");
            e.Property(x => x.TermAr).HasColumnName("term_ar").IsRequired();
            e.Property(x => x.TermEn).HasColumnName("term_en").IsRequired();
            e.Property(x => x.DefinitionAr).HasColumnName("definition_ar").IsRequired();
            e.Property(x => x.DefinitionEn).HasColumnName("definition_en").IsRequired();
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<LessonGlossaryTerm>(e =>
        {
            e.ToTable("LESSON_GLOSSARY_TERMS");
            e.HasKey(x => new { x.LessonId, x.TermId });
            e.Property(x => x.LessonId).HasColumnName("lesson_id");
            e.Property(x => x.TermId).HasColumnName("term_id");
            e.HasOne(x => x.Lesson).WithMany(x => x.GlossaryTerms)
                .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Term).WithMany(x => x.LessonTerms)
                .HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Summary>(e =>
        {
            e.ToTable("SUMMARIES");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("summary_id");
            e.Property(x => x.LessonId).HasColumnName("lesson_id");
            e.Property(x => x.Scope).HasColumnName("scope").HasConversion<string>();
            e.Property(x => x.Content).HasColumnName("content").IsRequired();
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.Lesson).WithMany(x => x.Summaries)
                .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        // ── Cluster 3 ──────────────────────────────────────────────
        modelBuilder.Entity<Exercise>(e =>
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
        });

        modelBuilder.Entity<ExerciseTestCase>(e =>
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
        });

        modelBuilder.Entity<Hint>(e =>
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
        });

        modelBuilder.Entity<ExerciseSubmission>(e =>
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
            e.HasOne(x => x.Student).WithMany()
                .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Exercise).WithMany(x => x.Submissions)
                .HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
        });

        // ── Cluster 4 ──────────────────────────────────────────────
        modelBuilder.Entity<Question>(e =>
        {
            e.ToTable("QUESTIONS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("question_id");
            e.Property(x => x.LessonId).HasColumnName("lesson_id");
            e.Property(x => x.QuestionText).HasColumnName("question_text").IsRequired();
            e.Property(x => x.QuestionType).HasColumnName("question_type").IsRequired();
            e.Property(x => x.Difficulty).HasColumnName("difficulty").IsRequired();
            e.Property(x => x.Explanation).HasColumnName("explanation");
            e.Property(x => x.IsDeleted).HasColumnName("is_deleted");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.Lesson).WithMany(x => x.Questions)
                .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<AnswerOption>(e =>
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
        });

        modelBuilder.Entity<Quiz>(e =>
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
        });

        modelBuilder.Entity<QuizQuestion>(e =>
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
        });

        modelBuilder.Entity<QuizAttempt>(e =>
        {
            e.ToTable("QUIZ_ATTEMPTS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("attempt_id");
            e.Property(x => x.StudentId).HasColumnName("student_id");
            e.Property(x => x.QuizId).HasColumnName("quiz_id");
            e.Property(x => x.Score).HasColumnName("score");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
            e.HasOne(x => x.Student).WithMany()
                .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Quiz).WithMany(x => x.Attempts)
                .HasForeignKey(x => x.QuizId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QuizAnswer>(e =>
        {
            e.ToTable("QUIZ_ANSWERS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("quiz_answer_id");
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
        });

        modelBuilder.Entity<MockExam>(e =>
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
        });

        modelBuilder.Entity<MockExamQuestion>(e =>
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
        });

        modelBuilder.Entity<MockExamAttempt>(e =>
        {
            e.ToTable("MOCK_EXAM_ATTEMPTS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("attempt_id");
            e.Property(x => x.StudentId).HasColumnName("student_id");
            e.Property(x => x.ExamId).HasColumnName("exam_id");
            e.Property(x => x.Score).HasColumnName("score");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
            e.HasOne(x => x.Student).WithMany()
                .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Exam).WithMany(x => x.Attempts)
                .HasForeignKey(x => x.ExamId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MockExamAnswer>(e =>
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
        });

        // ── Cluster 5 ──────────────────────────────────────────────
        modelBuilder.Entity<Progress>(e =>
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
        });

        modelBuilder.Entity<LearningRecommendation>(e =>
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
        });

        // ── Cluster 6 ──────────────────────────────────────────────
        modelBuilder.Entity<Badge>(e =>
        {
            e.ToTable("BADGES");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("badge_id");
            e.Property(x => x.Title).HasColumnName("title").IsRequired();
            e.Property(x => x.Description).HasColumnName("description").IsRequired();
            e.Property(x => x.Level).HasColumnName("level").HasConversion<string>();
            e.Property(x => x.PointsThreshold).HasColumnName("points_threshold");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<StudentBadge>(e =>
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
        });

        modelBuilder.Entity<PointsTransaction>(e =>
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
        });

        modelBuilder.Entity<Streak>(e =>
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
        });

        // ── Cluster 7 ──────────────────────────────────────────────
        modelBuilder.Entity<CommunityPost>(e =>
        {
            e.ToTable("COMMUNITY_POSTS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("post_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.LessonId).HasColumnName("lesson_id");
            e.Property(x => x.Title).HasColumnName("title").IsRequired();
            e.Property(x => x.Content).HasColumnName("content").IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(x => x.User).WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lesson).WithMany()
                .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CommunityAnswer>(e =>
        {
            e.ToTable("COMMUNITY_ANSWERS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("answer_id");
            e.Property(x => x.PostId).HasColumnName("post_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.Content).HasColumnName("content").IsRequired();
            e.Property(x => x.IsBestAnswer).HasColumnName("is_best_answer");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.Post).WithMany(x => x.Answers)
                .HasForeignKey(x => x.PostId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        // ── Cluster 8 ──────────────────────────────────────────────
        modelBuilder.Entity<AiInteraction>(e =>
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
        });

        // ── Cluster 9 ──────────────────────────────────────────────
        modelBuilder.Entity<ContentRevision>(e =>
        {
            e.ToTable("CONTENT_REVISIONS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("revision_id");
            e.Property(x => x.EntityType).HasColumnName("entity_type").IsRequired();
            e.Property(x => x.EntityId).HasColumnName("entity_id");
            e.Property(x => x.ContentSnapshot).HasColumnName("content_snapshot").IsRequired();
            e.Property(x => x.AuthorId).HasColumnName("author_id");
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.Author).WithMany()
                .HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ContentReview>(e =>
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
        });

        modelBuilder.Entity<AuditLog>(e =>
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
        });

        // ── Infrastructure ─────────────────────────────────────────
        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.ToTable("REFRESH_TOKENS");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("token_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.TokenHash).HasColumnName("token_hash").IsRequired();
            e.Property(x => x.IsRevoked).HasColumnName("is_revoked");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne(x => x.User).WithMany(x => x.RefreshTokens)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
