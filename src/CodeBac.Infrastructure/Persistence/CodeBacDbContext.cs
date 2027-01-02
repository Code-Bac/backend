using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using CodeBac.Infrastructure.Identity;

namespace CodeBac.Infrastructure.Persistence;

public class CodeBacDbContext : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>, IDataProtectionKeyContext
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
    public DbSet<StudentHintConsumption> StudentHintConsumptions => Set<StudentHintConsumption>();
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
    public DbSet<ContentReindexQueue> ContentReindexQueue => Set<ContentReindexQueue>();

    // Infrastructure
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CodeBacDbContext).Assembly);
    }

    /// <summary>
    /// Acquires a transaction-scoped PostgreSQL advisory lock for <paramref name="lockKey"/>.
    /// Combined with <see cref="System.Data.IsolationLevel.ReadCommitted"/>, this implements the §6.3
    /// entity-scoped serialization invariant without causing false-positive SSI serialization aborts
    /// across unrelated rows. Must be called inside an active database transaction.
    /// </summary>
    public Task AcquireAdvisoryLockAsync(string lockKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockKey);
        if (Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "AcquireAdvisoryLockAsync must be called inside an active database transaction.");
        }

        return Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));",
            ct);
    }
}
