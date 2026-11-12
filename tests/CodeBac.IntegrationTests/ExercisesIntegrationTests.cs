using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

public class ExercisesIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ExercisesIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<CodeBacDbContext> GetDbContextAsync()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private async Task<User> CreateStudentUserAsync(CodeBacDbContext db, Guid studentId)
    {
        var user = new User
        {
            Id = studentId,
            Email = $"student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Test Student {studentId:N}",
            CreatedAt = DateTime.UtcNow
        };
        db.Users.Add(user);

        var profile = new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        };
        db.StudentProfiles.Add(profile);
        await db.SaveChangesAsync();

        return user;
    }

    private async Task<(Subject Subject, Unit Unit, Lesson Lesson, Exercise Exercise)> SeedExerciseGraphAsync(CodeBacDbContext db)
    {
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة البرمجة",
            TitleEn = "Programming Subject",
            Description = "Learn programming",
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);

        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "الوحدة الأولى",
            TitleEn = "Unit 1",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Units.Add(unit);

        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس البايثون",
            TitleEn = "Python Lesson",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Lessons.Add(lesson);

        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Sum Two Numbers",
            Description = "Read two integers from stdin and print their sum.",
            StarterCode = "a = int(input())\nb = int(input())\n# Print sum here",
            SolutionCode = "a = int(input())\nb = int(input())\nprint(a + b)",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Exercises.Add(exercise);

        // Test Case 1: Visible
        db.ExerciseTestCases.Add(new ExerciseTestCase
        {
            Id = Guid.NewGuid(),
            ExerciseId = exercise.Id,
            Input = "3\n5\n",
            ExpectedOutput = "8\n",
            IsHidden = false,
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        });

        // Test Case 2: Hidden
        db.ExerciseTestCases.Add(new ExerciseTestCase
        {
            Id = Guid.NewGuid(),
            ExerciseId = exercise.Id,
            Input = "10\n20\n",
            ExpectedOutput = "30\n",
            IsHidden = true,
            OrderIndex = 2,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
        return (subject, unit, lesson, exercise);
    }

    [Fact]
    public async Task GetExercise_ReturnsVisibleTestCases_AndExcludesHiddenTestCases()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var response = await client.GetAsync($"/api/v1/exercises/{exercise.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<ExerciseDetailDto>();
        dto.Should().NotBeNull();
        dto!.ExerciseId.Should().Be(exercise.Id);
        dto.Title.Should().Be("Sum Two Numbers");
        dto.SubmissionsUsed.Should().Be(0);
        dto.SubmissionsRemaining.Should().Be(5);
        dto.IsSolved.Should().BeFalse();

        // Exactly 1 visible test case returned, hidden is excluded
        dto.TestCases.Should().HaveCount(1);
        dto.TestCases.First().Input.Should().Be("3\n5\n");
    }

    [Fact]
    public async Task GetSolution_WhenNotSolvedAndLessThan5Attempts_Returns403Forbidden()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var response = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/solution");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetSolution_WhenSolved_Returns200WithSolutionCode()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        // Record a solved submission
        db.ExerciseSubmissions.Add(new ExerciseSubmission
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExerciseId = exercise.Id,
            SubmittedCode = exercise.SolutionCode,
            Status = SubmissionStatus.Completed,
            AttemptNumber = 1,
            IsCorrect = true,
            SubmittedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var response = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/solution");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<ReferenceSolutionDto>();
        dto.Should().NotBeNull();
        dto!.SolutionCode.Should().Be(exercise.SolutionCode);
    }

    [Fact]
    public async Task GetSolution_When5FailedAttempts_Returns200WithSolutionCode()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        // Record 5 failed submissions
        for (int i = 1; i <= 5; i++)
        {
            db.ExerciseSubmissions.Add(new ExerciseSubmission
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                ExerciseId = exercise.Id,
                SubmittedCode = "print('wrong')",
                Status = SubmissionStatus.Completed,
                AttemptNumber = i,
                IsCorrect = false,
                SubmittedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var response = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/solution");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<ReferenceSolutionDto>();
        dto.Should().NotBeNull();
        dto!.SolutionCode.Should().Be(exercise.SolutionCode);
    }

    [Fact]
    public async Task SubmitExercise_WhenCorrectCode_PassesAllTests_AssignsAttempt1_Awards20Points()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, lesson, exercise) = await SeedExerciseGraphAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a + b)"
        );

        var response = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<SubmissionResultDto>();
        result.Should().NotBeNull();
        result!.IsCorrect.Should().BeTrue();
        result.Status.Should().Be("Completed");
        result.AttemptNumber.Should().Be(1);
        result.PointsAwarded.Should().Be(20);
        result.SubmissionsRemaining.Should().Be(4);

        // Verify test case confidentiality for hidden test
        var hiddenResult = result.TestCaseResults.FirstOrDefault(tc => tc.IsHidden);
        hiddenResult.Should().NotBeNull();
        hiddenResult!.Passed.Should().BeTrue();
        hiddenResult.ActualOutput.Should().BeNull();
        hiddenResult.ExpectedOutput.Should().BeNull();

        // Verify points transaction in DB
        await using var verifyDb = await GetDbContextAsync();
        var profile = await verifyDb.StudentProfiles.FirstOrDefaultAsync(sp => sp.StudentId == studentId);
        profile.Should().NotBeNull();
        profile!.TotalPoints.Should().Be(30); // 20 exercise + 10 lesson completion bonus (Q1 A1)

        var pointsTx = await verifyDb.PointsTransactions.FirstOrDefaultAsync(p => p.StudentId == studentId && p.Reason == $"exercise:{exercise.Id}");
        pointsTx.Should().NotBeNull();
        pointsTx!.Points.Should().Be(20);

        var lessonBonus = await verifyDb.PointsTransactions.FirstOrDefaultAsync(p => p.StudentId == studentId && p.Reason == $"lesson:{lesson.Id}");
        lessonBonus.Should().NotBeNull("exercise-driven completion must award the same 10-point lesson bonus as the manual path");
        lessonBonus!.Points.Should().Be(10);

        // Verify lesson progress completion
        var progress = await verifyDb.Progresses.FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.Completed);
        progress.CompletionPercentage.Should().Be(100.0m);
    }

    [Fact]
    public async Task SubmitExercise_WhenDuplicateCorrectSubmission_AwardsZeroAdditionalPoints_Idempotent()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a + b)"
        );

        // First submission awards 20
        var firstResponse = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request);
        firstResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = await firstResponse.Content.ReadFromJsonAsync<SubmissionResultDto>();
        firstResult!.PointsAwarded.Should().Be(20);

        // Second submission awards 0 (deduplicated)
        var secondResponse = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request);
        secondResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondResult = await secondResponse.Content.ReadFromJsonAsync<SubmissionResultDto>();
        secondResult!.PointsAwarded.Should().Be(0);
        secondResult.AttemptNumber.Should().Be(2);

        await using var verifyDb = await GetDbContextAsync();
        var profile = await verifyDb.StudentProfiles.FirstOrDefaultAsync(sp => sp.StudentId == studentId);
        profile!.TotalPoints.Should().Be(30); // 20 exercise + 10 lesson bonus, awarded once
    }

    [Fact]
    public async Task SubmitExercise_WhenIncorrectCode_FailsTests_HidesHiddenDetails()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a - b)" // Wrong logic
        );

        var response = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<SubmissionResultDto>();
        result.Should().NotBeNull();
        result!.IsCorrect.Should().BeFalse();
        result.Status.Should().Be("Completed");
        result.AttemptNumber.Should().Be(1);
        result.PointsAwarded.Should().Be(0);

        var visibleResult = result.TestCaseResults.FirstOrDefault(tc => !tc.IsHidden);
        visibleResult.Should().NotBeNull();
        visibleResult!.Passed.Should().BeFalse();
        visibleResult.ActualOutput.Should().NotBeNull(); // Visible reveals output

        var hiddenResult = result.TestCaseResults.FirstOrDefault(tc => tc.IsHidden);
        hiddenResult.Should().NotBeNull();
        hiddenResult!.Passed.Should().BeFalse();
        hiddenResult.ActualOutput.Should().BeNull(); // Hidden does NOT reveal output
        hiddenResult.ExpectedOutput.Should().BeNull();
    }

    [Fact]
    public async Task SubmitExercise_When5AttemptsConsumed_Rejects6thAttemptWith409Conflict()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, _, exercise) = await SeedExerciseGraphAsync(db);

        // Pre-seed 5 consumed attempts
        for (int i = 1; i <= 5; i++)
        {
            db.ExerciseSubmissions.Add(new ExerciseSubmission
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                ExerciseId = exercise.Id,
                SubmittedCode = "print('fail')",
                Status = SubmissionStatus.Completed,
                AttemptNumber = i,
                IsCorrect = false,
                SubmittedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a + b)"
        );

        var response = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task SubmitExercise_WhenLessonPartiallySolved_TracksPercentage_AndAwardsNoLessonBonus()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var (_, _, lesson, exercise) = await SeedExerciseGraphAsync(db);

        // A second, unsolved exercise in the same lesson keeps the lesson in progress.
        db.Exercises.Add(new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Multiply Two Numbers",
            Description = "Read two integers and print their product.",
            StarterCode = "a = int(input())\nb = int(input())",
            SolutionCode = "a = int(input())\nb = int(input())\nprint(a * b)",
            OrderIndex = 2,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a + b)"
        );

        var response = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var verifyDb = await GetDbContextAsync();

        var progress = await verifyDb.Progresses
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);

        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.InProgress);
        progress.CompletionPercentage.Should().Be(50.0m);

        var lessonBonus = await verifyDb.PointsTransactions
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.Reason == $"lesson:{lesson.Id}");
        lessonBonus.Should().BeNull("the lesson bonus is only awarded when every exercise is solved");
    }
}

