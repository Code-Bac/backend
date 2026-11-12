using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.BackgroundJobs;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Guards the AI feedback claim query. The claim is an <c>UPDATE ... RETURNING</c> statement,
/// and EF cannot compose an <c>Include()</c> over it without wrapping the UPDATE in a FROM
/// subquery, which Postgres rejects. These tests execute the real SQL against Postgres so a
/// regression fails here instead of spamming the worker log with SqlState 42601.
/// </summary>
public class AiFeedbackClaimTests : IClassFixture<TestWebApplicationFactory>
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private readonly TestWebApplicationFactory _factory;

    public AiFeedbackClaimTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private static async Task<Exercise> SeedExerciseAsync(CodeBacDbContext db)
    {
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة",
            TitleEn = "Claim Subject",
            CreatedAt = DateTime.UtcNow
        };

        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة",
            TitleEn = "Claim Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس",
            TitleEn = "Claim Lesson",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Claim Exercise",
            Description = "Exercise used to verify AI feedback claiming.",
            StarterCode = "print()",
            SolutionCode = "print(1)",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);

        return exercise;
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();

        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"claim_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Claim Student {studentId:N}",
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
        return studentId;
    }

    private static ExerciseSubmission NewSubmission(
        Guid studentId,
        Guid exerciseId,
        DateTime submittedAt,
        string? aiFeedback = "PENDING",
        int retryCount = 0,
        SubmissionStatus status = SubmissionStatus.Completed)
        => new()
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExerciseId = exerciseId,
            SubmittedCode = "print(1)",
            Status = status,
            IsCorrect = status == SubmissionStatus.Completed,
            AiFeedback = aiFeedback,
            AiRetryCount = retryCount,
            SubmittedAt = submittedAt,
            CreatedAt = submittedAt
        };

    /// <summary>
    /// Rows are seeded inside a transaction that is rolled back, so tests never leave
    /// claimable rows behind and the hosted worker cannot steal them.
    /// </summary>
    private static DateTime OldTimestamp(int yearsAgo) => DateTime.UtcNow.AddYears(-yearsAgo);

    [Fact]
    public async Task ClaimNextAsync_MarksSubmissionProcessing_AndLeasesIt()
    {
        await using var db = GetDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);
        await db.SaveChangesAsync();

        var submission = NewSubmission(studentId, exercise.Id, OldTimestamp(10));
        db.ExerciseSubmissions.Add(submission);
        await db.SaveChangesAsync();

        var workerToken = Guid.NewGuid();
        var claimedId = await AiFeedbackClaim.ClaimNextAsync(db, workerToken, Lease);

        claimedId.Should().Be(submission.Id);

        await db.Entry(submission).ReloadAsync();
        submission.AiFeedback.Should().Be("PROCESSING");
        submission.AiLeaseToken.Should().Be(workerToken);
        submission.AiRetryCount.Should().Be(1);
        submission.AiLeaseUntil.Should().NotBeNull();
        submission.AiLeaseUntil!.Value.Should().BeAfter(DateTime.UtcNow);

        // The regression itself: the claimed row must still be loadable with its Exercise.
        var loaded = await db.ExerciseSubmissions
            .Include(s => s.Exercise)
            .FirstOrDefaultAsync(s => s.Id == claimedId);

        loaded.Should().NotBeNull();
        loaded!.Exercise.Should().NotBeNull("the claim must be followed by a composable load");

        await tx.RollbackAsync();
    }

    [Fact]
    public async Task ClaimNextAsync_SkipsRetryExhaustedAndUnfinishedSubmissions()
    {
        await using var db = GetDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);
        await db.SaveChangesAsync();

        // Older, but both must be filtered out by the claim predicate.
        db.ExerciseSubmissions.Add(NewSubmission(studentId, exercise.Id, OldTimestamp(12), retryCount: 3));
        db.ExerciseSubmissions.Add(NewSubmission(
            studentId, exercise.Id, OldTimestamp(11), status: SubmissionStatus.Pending));

        var claimable = NewSubmission(studentId, exercise.Id, OldTimestamp(10));
        db.ExerciseSubmissions.Add(claimable);
        await db.SaveChangesAsync();

        var claimedId = await AiFeedbackClaim.ClaimNextAsync(db, Guid.NewGuid(), Lease);

        claimedId.Should().Be(claimable.Id);

        await tx.RollbackAsync();
    }

    [Fact]
    public async Task ClaimNextAsync_DoesNotHandTheSameSubmissionToASecondWorker()
    {
        await using var db = GetDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);
        await db.SaveChangesAsync();

        var submission = NewSubmission(studentId, exercise.Id, OldTimestamp(10));
        db.ExerciseSubmissions.Add(submission);
        await db.SaveChangesAsync();

        var firstClaim = await AiFeedbackClaim.ClaimNextAsync(db, Guid.NewGuid(), Lease);
        var secondClaim = await AiFeedbackClaim.ClaimNextAsync(db, Guid.NewGuid(), Lease);

        firstClaim.Should().Be(submission.Id);
        secondClaim.Should().NotBe(submission.Id, "an active lease must keep the job with its owner");

        await tx.RollbackAsync();
    }

    [Fact]
    public async Task ClaimNextAsync_ReclaimsJobWhoseLeaseAlreadyExpired()
    {
        await using var db = GetDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);
        await db.SaveChangesAsync();

        var abandoned = NewSubmission(studentId, exercise.Id, OldTimestamp(10), aiFeedback: "PROCESSING");
        abandoned.AiLeaseToken = Guid.NewGuid();
        abandoned.AiLeaseUntil = DateTime.UtcNow.AddMinutes(-1);
        abandoned.AiRetryCount = 1;

        db.ExerciseSubmissions.Add(abandoned);
        await db.SaveChangesAsync();

        var newToken = Guid.NewGuid();
        var claimedId = await AiFeedbackClaim.ClaimNextAsync(db, newToken, Lease);

        claimedId.Should().Be(abandoned.Id);

        await db.Entry(abandoned).ReloadAsync();
        abandoned.AiLeaseToken.Should().Be(newToken);
        abandoned.AiRetryCount.Should().Be(2);

        await tx.RollbackAsync();
    }
}
