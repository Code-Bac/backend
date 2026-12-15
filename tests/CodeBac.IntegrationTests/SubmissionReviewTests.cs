using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SubmissionReviewTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SubmissionReviewTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PendingState()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);

        var queued = SeedSubmission(db, studentId, exercise.Id, isCorrect: true, aiFeedback: ExerciseSubmission.AiFeedbackPending, attemptNumber: 1);
        var processing = SeedSubmission(db, studentId, exercise.Id, isCorrect: true, aiFeedback: ExerciseSubmission.AiFeedbackProcessing, attemptNumber: 2);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        foreach (var sub in new[] { queued, processing })
        {
            var resp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions/{sub.Id}/review");
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var dto = await resp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
            dto.Should().NotBeNull();
            dto!.SubmissionId.Should().Be(sub.Id);
            dto.ExerciseId.Should().Be(exercise.Id);
            dto.Status.Should().Be("pending");
            dto.Feedback.Should().BeNull("internal PENDING/PROCESSING sentinels must never leak as feedback");
        }
    }

    [Fact]
    public async Task AvailableWithFeedback()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);

        const string expectedFeedback = "Great job! Your loop runs in O(n) time and handles edge cases cleanly.";
        var sub = SeedSubmission(db, studentId, exercise.Id, isCorrect: true, aiFeedback: expectedFeedback);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions/{sub.Id}/review");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.SubmissionId.Should().Be(sub.Id);
        dto.ExerciseId.Should().Be(exercise.Id);
        dto.Status.Should().Be("available");
        dto.Feedback.Should().Be(expectedFeedback);
    }

    [Fact]
    public async Task UnavailableState()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);

        var failedReview = SeedSubmission(db, studentId, exercise.Id, isCorrect: true, aiFeedback: ExerciseSubmission.AiFeedbackUnavailable, attemptNumber: 1);
        var wrongSubmission = SeedSubmission(db, studentId, exercise.Id, isCorrect: false, aiFeedback: null, attemptNumber: 2);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        foreach (var sub in new[] { failedReview, wrongSubmission })
        {
            var resp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions/{sub.Id}/review");
            resp.StatusCode.Should().Be(HttpStatusCode.OK);

            var dto = await resp.Content.ReadFromJsonAsync<SubmissionReviewDto>(TestJson.Options);
            dto.Should().NotBeNull();
            dto!.SubmissionId.Should().Be(sub.Id);
            dto.Status.Should().Be("unavailable");
            dto.Feedback.Should().BeNull();
        }
    }

    [Fact]
    public async Task Ownership_Returns404()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var ownerId = await SeedStudentAsync(db);
        var otherStudentId = await SeedStudentAsync(db);
        var exerciseA = await SeedExerciseAsync(db);
        var exerciseB = await SeedExerciseAsync(db);
        var deletedExercise = await SeedExerciseAsync(db, softDeleted: true);

        var ownerSub = SeedSubmission(db, ownerId, exerciseA.Id, isCorrect: true, aiFeedback: "Private review");
        var deletedExSub = SeedSubmission(db, ownerId, deletedExercise.Id, isCorrect: true, aiFeedback: "Deleted exercise review");
        await db.SaveChangesAsync();

        var otherClient = _factory.CreateAuthenticatedClient(otherStudentId);
        var ownerClient = _factory.CreateAuthenticatedClient(ownerId);

        // Other student cannot read owner's review
        (await otherClient.GetAsync($"/api/v1/exercises/{exerciseA.Id}/submissions/{ownerSub.Id}/review"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Wrong exerciseId for owner's submission returns 404
        (await ownerClient.GetAsync($"/api/v1/exercises/{exerciseB.Id}/submissions/{ownerSub.Id}/review"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Soft-deleted exercise returns 404
        (await ownerClient.GetAsync($"/api/v1/exercises/{deletedExercise.Id}/submissions/{deletedExSub.Id}/review"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Non-existent submission returns 404
        (await ownerClient.GetAsync($"/api/v1/exercises/{exerciseA.Id}/submissions/{Guid.NewGuid()}/review"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static ExerciseSubmission SeedSubmission(
        CodeBacDbContext db,
        Guid studentId,
        Guid exerciseId,
        bool isCorrect,
        string? aiFeedback,
        int attemptNumber = 1)
    {
        var sub = new ExerciseSubmission
        {
            StudentId = studentId,
            ExerciseId = exerciseId,
            SubmittedCode = "print(42)",
            Status = SubmissionStatus.Completed,
            AttemptNumber = attemptNumber,
            IsCorrect = isCorrect,
            AiFeedback = aiFeedback,
            SubmittedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        db.ExerciseSubmissions.Add(sub);
        return sub;
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c2_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C2 Student {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = id,
            TotalPoints = 0,
            LeaderboardOptIn = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Exercise> SeedExerciseAsync(CodeBacDbContext db, bool softDeleted = false)
    {
        var subject = new Subject
        {
            TitleAr = "مادة C2",
            TitleEn = $"C2 Subject {Guid.NewGuid():N}",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = "وحدة C2",
            TitleEn = "C2 Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = "درس C2",
            TitleEn = "C2 Lesson",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var exercise = new Exercise
        {
            LessonId = lesson.Id,
            Title = "C2 Exercise",
            Description = "Review state test exercise",
            SolutionCode = "print(42)",
            Difficulty = "Easy",
            OrderIndex = 1,
            IsDeleted = softDeleted,
            DeletedAt = softDeleted ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        await db.SaveChangesAsync();
        return exercise;
    }
}

