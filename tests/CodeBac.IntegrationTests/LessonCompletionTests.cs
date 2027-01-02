using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class LessonCompletionTests : IClassFixture<TestWebApplicationFactory>
{
    private const string ValidSumCode = "a = int(input())\nb = int(input())\nprint(a + b)";
    private const string WrongSumCode = "a = int(input())\nb = int(input())\nprint(a - b)";

    private readonly TestWebApplicationFactory _factory;

    public LessonCompletionTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private async Task<(Guid StudentId, Subject Subject, Lesson Lesson, List<Exercise> Exercises)> SeedLessonWithExercisesAsync(
        CodeBacDbContext db,
        int exerciseCount)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b2_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "B2 Test Student",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة B2",
            TitleEn = "B2 Subject",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة B2",
            TitleEn = "B2 Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس B2",
            TitleEn = "B2 Lesson",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        var exercises = new List<Exercise>();
        for (var i = 1; i <= exerciseCount; i++)
        {
            var ex = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = $"Exercise {i}",
                Description = "Add two integers.",
                StarterCode = "a = int(input())\nb = int(input())",
                SolutionCode = ValidSumCode,
                OrderIndex = i,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(ex);
            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = ex.Id,
                Input = "2\n3\n",
                ExpectedOutput = "5",
                IsHidden = false,
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });
            exercises.Add(ex);
        }

        await db.SaveChangesAsync();
        return (studentId, subject, lesson, exercises);
    }

    private static async Task<SubmissionResultDto> SubmitAsync(HttpClient client, Guid exerciseId, string code, string? idempotencyKey = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exerciseId}/submit")
        {
            Content = JsonContent.Create(new SubmitExerciseRequest(code))
        };
        if (idempotencyKey is not null)
        {
            req.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        var resp = await client.SendAsync(req);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        dto.Should().NotBeNull();
        return dto!;
    }

    [Fact]
    public async Task AllSolved_AwardsLessonBonus()
    {
        await using var db = GetDbContext();
        var (studentId, subject, lesson, exercises) = await SeedLessonWithExercisesAsync(db, exerciseCount: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var first = await SubmitAsync(client, exercises[0].Id, ValidSumCode);
        first.PointsAwarded.Should().Be(20);

        var second = await SubmitAsync(client, exercises[1].Id, ValidSumCode);
        second.PointsAwarded.Should().Be(20);

        await using var verifyDb = GetDbContext();
        var progress = await verifyDb.Progresses.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.Completed);
        progress.CompletionPercentage.Should().Be(100.0m);

        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(50);

        var lessonBonus = await verifyDb.PointsTransactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.StudentId == studentId && t.Reason == $"lesson:{lesson.Id}");
        lessonBonus.Should().NotBeNull();
        lessonBonus!.Points.Should().Be(10);

        var units = await client.GetFromJsonAsync<List<UnitDto>>($"/api/v1/subjects/{subject.Id}/units", TestJson.Options);
        units!.SelectMany(u => u.Lessons).Single(l => l.Id == lesson.Id).Status.Should().Be(ProgressStatus.Completed);
    }

    [Fact]
    public async Task SomeAttempted_CompletesWithoutBonus()
    {
        await using var db = GetDbContext();
        var (studentId, subject, lesson, exercises) = await SeedLessonWithExercisesAsync(db, exerciseCount: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Exercise 1: Solved (+20)
        var solvedResult = await SubmitAsync(client, exercises[0].Id, ValidSumCode);
        solvedResult.IsCorrect.Should().BeTrue();
        solvedResult.ExerciseStatus.Should().Be(nameof(ExerciseState.Solved));

        // Exercise 2: 5 failed submissions -> Attempted (+0)
        for (var attempt = 1; attempt <= Exercise.MaxAttempts; attempt++)
        {
            var failResult = await SubmitAsync(client, exercises[1].Id, WrongSumCode);
            failResult.IsCorrect.Should().BeFalse();
            failResult.AttemptNumber.Should().Be(attempt);
        }

        // Attempted is final: 6th attempt must be rejected with 409 and never become Solved
        var sixthResp = await client.PostAsJsonAsync($"/api/v1/exercises/{exercises[1].Id}/submit", new SubmitExerciseRequest(ValidSumCode));
        sixthResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var sixthBody = await sixthResp.Content.ReadAsStringAsync();
        sixthBody.Should().Contain(ErrorCodes.AttemptLimitReached);

        await using var verifyDb = GetDbContext();
        var progress = await verifyDb.Progresses.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.Completed);
        progress.CompletionPercentage.Should().Be(100.0m);

        var bonusRow = await verifyDb.PointsTransactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.StudentId == studentId && t.Reason == $"lesson:{lesson.Id}");
        bonusRow.Should().BeNull("lesson bonus is withheld when any exercise is Attempted");

        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(20);

        var units = await client.GetFromJsonAsync<List<UnitDto>>($"/api/v1/subjects/{subject.Id}/units", TestJson.Options);
        units!.SelectMany(u => u.Lessons).Single(l => l.Id == lesson.Id).Status.Should().Be(ProgressStatus.Completed);
    }

    [Fact]
    public async Task UntouchedExercise_StaysInProgress()
    {
        await using var db = GetDbContext();
        var (studentId, _, lesson, exercises) = await SeedLessonWithExercisesAsync(db, exerciseCount: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Exhaust attempts on exercise 1 while leaving exercise 2 untouched
        for (var attempt = 1; attempt <= Exercise.MaxAttempts; attempt++)
        {
            await SubmitAsync(client, exercises[0].Id, WrongSumCode);
        }

        await using var verifyDb = GetDbContext();
        var progress = await verifyDb.Progresses.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.InProgress);
        progress.CompletionPercentage.Should().Be(0.0m);

        var bonusRow = await verifyDb.PointsTransactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.StudentId == studentId && t.Reason == $"lesson:{lesson.Id}");
        bonusRow.Should().BeNull();
    }

    [Fact]
    public async Task PartialCompletion_Is80Percent()
    {
        await using var db = GetDbContext();
        var (studentId, _, lesson, exercises) = await SeedLessonWithExercisesAsync(db, exerciseCount: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        for (var i = 0; i < 4; i++)
        {
            var res = await SubmitAsync(client, exercises[i].Id, ValidSumCode);
            res.PointsAwarded.Should().Be(20);
        }

        await using var verifyDb = GetDbContext();
        var progress = await verifyDb.Progresses.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.InProgress);
        progress.CompletionPercentage.Should().Be(80.0m);

        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(80);
    }

    [Fact]
    public async Task AllAttempted_CompletesForProgression()
    {
        await using var db = GetDbContext();
        var (studentId, subject, lesson, exercises) = await SeedLessonWithExercisesAsync(db, exerciseCount: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        foreach (var ex in exercises)
        {
            for (var attempt = 1; attempt <= Exercise.MaxAttempts; attempt++)
            {
                var res = await SubmitAsync(client, ex.Id, WrongSumCode);
                if (attempt == Exercise.MaxAttempts)
                {
                    res.ExerciseStatus.Should().Be(nameof(ExerciseState.Attempted));
                }
            }
        }

        await using var verifyDb = GetDbContext();
        var progress = await verifyDb.Progresses.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.Completed);
        progress.CompletionPercentage.Should().Be(100.0m);

        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(0);

        var bonusRow = await verifyDb.PointsTransactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.StudentId == studentId && t.Reason == $"lesson:{lesson.Id}");
        bonusRow.Should().BeNull();

        var units = await client.GetFromJsonAsync<List<UnitDto>>($"/api/v1/subjects/{subject.Id}/units", TestJson.Options);
        units!.SelectMany(u => u.Lessons).Single(l => l.Id == lesson.Id).Status.Should().Be(ProgressStatus.Completed);
    }

    [Fact]
    public async Task RetryFinalSubmission_DoesNotDoubleAward()
    {
        await using var db = GetDbContext();
        var (studentId, _, lesson, exercises) = await SeedLessonWithExercisesAsync(db, exerciseCount: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        await SubmitAsync(client, exercises[0].Id, ValidSumCode);

        var key = Guid.NewGuid().ToString("N");
        var firstFinal = await SubmitAsync(client, exercises[1].Id, ValidSumCode, idempotencyKey: key);
        firstFinal.PointsAwarded.Should().Be(20);

        // Retry with same Idempotency-Key replays cached response without re-awarding
        var idempotentRetry = await SubmitAsync(client, exercises[1].Id, ValidSumCode, idempotencyKey: key);
        idempotentRetry.SubmissionId.Should().Be(firstFinal.SubmissionId);
        idempotentRetry.PointsAwarded.Should().Be(20);

        // Submitting again with a fresh request also does not double-award exercise or lesson bonus
        var secondSubmit = await SubmitAsync(client, exercises[1].Id, ValidSumCode);
        secondSubmit.PointsAwarded.Should().Be(0);

        await using var verifyDb = GetDbContext();
        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(50);

        var ledgerCount = await verifyDb.PointsTransactions.AsNoTracking()
            .CountAsync(t => t.StudentId == studentId);
        ledgerCount.Should().Be(3); // exercise:1, exercise:2, lesson:id
    }

    [Fact]
    public async Task NoExerciseManualCompletion_AwardsTen()
    {
        await using var db = GetDbContext();
        var (studentId, subject, lesson, _) = await SeedLessonWithExercisesAsync(db, exerciseCount: 0);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var resp1 = await client.PatchAsJsonAsync($"/api/v1/lessons/{lesson.Id}/progress", new ProgressUpdateDto(ProgressStatus.Completed), TestJson.Options);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc1 = JsonDocument.Parse(await resp1.Content.ReadAsStringAsync()))
        {
            doc1.RootElement.GetProperty("status").GetString().Should().Be("completed");
            doc1.RootElement.GetProperty("completionPercentage").GetDecimal().Should().Be(100.0m);
            doc1.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(10);
        }

        // Retrying manual completion never awards again
        var resp2 = await client.PatchAsJsonAsync($"/api/v1/lessons/{lesson.Id}/progress", new ProgressUpdateDto(ProgressStatus.Completed), TestJson.Options);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync()))
        {
            doc2.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(0);
        }

        await using var verifyDb = GetDbContext();
        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(10);

        var units = await client.GetFromJsonAsync<List<UnitDto>>($"/api/v1/subjects/{subject.Id}/units", TestJson.Options);
        units!.SelectMany(u => u.Lessons).Single(l => l.Id == lesson.Id).Status.Should().Be(ProgressStatus.Completed);
    }
}

