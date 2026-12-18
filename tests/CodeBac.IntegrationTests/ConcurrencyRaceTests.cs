using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Execution-Plan 6.2 race tests: the attempt quota and the points ledger must stay
/// correct when the same student fires concurrent requests at the same resource.
/// </summary>
public class ConcurrencyRaceTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ConcurrencyRaceTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private static async Task<Guid> CreateStudentAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"race_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Race Student {studentId:N}",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return studentId;
    }

    private static async Task<(Lesson Lesson, Exercise Exercise)> CreateLessonWithExerciseAsync(
        CodeBacDbContext db, bool withExercise)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة اختبار التزامن",
            TitleEn = $"Race Subject {suffix}",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة اختبار التزامن",
            TitleEn = $"Race Unit {suffix}",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس اختبار التزامن",
            TitleEn = $"Race Lesson {suffix}",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        Exercise exercise;
        if (withExercise)
        {
            exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "Race Exercise",
                Description = "Read two integers and print their sum.",
                StarterCode = "a = int(input())\nb = int(input())\n",
                SolutionCode = "a = int(input())\nb = int(input())\nprint(a + b)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(exercise);

            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "3\n5\n",
                ExpectedOutput = "8",
                IsHidden = false,
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });
            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "10\n20\n",
                ExpectedOutput = "30",
                IsHidden = true,
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            });
        }
        else
        {
            // The no-exercise lesson is completed through PATCH /progress; the exercise
            // value is unused by the dedicated race test but keeps the helper uniform.
            exercise = null!;
        }

        await db.SaveChangesAsync();
        return (lesson, exercise);
    }

    [Fact]
    public async Task ParallelExerciseSubmissions_ConsumeExactlyFiveAttempts_WithUniqueNumbers()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, exercise) = await CreateLessonWithExerciseAsync(db, withExercise: true);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a + b)");

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request)));

        var accepted = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        accepted.Should().Be(5, "the advisory-locked lease stage must admit at most five attempts");

        var rejected = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);
        rejected.Should().Be(5, "the remaining submissions must be rejected with 409");

        await using var verifyDb = GetDbContext();
        var attempts = await verifyDb.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId
                        && s.ExerciseId == exercise.Id
                        && s.AttemptNumber != null)
            .Select(s => s.AttemptNumber!.Value)
            .ToListAsync();

        attempts.Should().HaveCount(5, "exactly five attempts may be consumed");
        attempts.Should().OnlyHaveUniqueItems("concurrency must not duplicate attempt numbers");
        attempts.OrderBy(n => n).Should().Equal(1, 2, 3, 4, 5);
    }

    [Fact]
    public async Task ParallelLessonCompletions_AwardTenPointsExactlyOnce()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (lesson, _) = await CreateLessonWithExerciseAsync(db, withExercise: false);

        // Pre-create the progress row so this test isolates the ledger dedup from the
        // separate (unique-index protected) progress-row insert.
        db.Progresses.Add(new Progress
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            LessonId = lesson.Id,
            Status = ProgressStatus.InProgress,
            CompletionPercentage = 0m,
            LastAccessedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            client.PatchAsJsonAsync(
                $"/api/v1/lessons/{lesson.Id}/progress",
                new { status = "Completed" })));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

        var awarded = 0;
        foreach (var response in responses)
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            awarded += body.RootElement.GetProperty("pointsAwarded").GetInt32();
        }
        awarded.Should().Be(10, "the lesson bonus must be awarded exactly once across ten races");

        await using var verifyDb = GetDbContext();

        var ledgerRows = await verifyDb.PointsTransactions
            .AsNoTracking()
            .CountAsync(p => p.StudentId == studentId && p.Reason == $"lesson:{lesson.Id}");
        ledgerRows.Should().Be(1, "UNIQUE (student_id, reason) must collapse concurrent inserts");

        var profile = await verifyDb.StudentProfiles
            .AsNoTracking()
            .FirstAsync(p => p.StudentId == studentId);
        profile.TotalPoints.Should().Be(10, "the profile balance must not double-count the bonus");
    }

    [Fact]
    public async Task ConcurrentApproval_ProducesOneWinnerAndZeroDuplicateEntities()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "race_app");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "race_app");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var token = $"raceapp_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/quiz",
            ContentTypeTestMatrix.BuildCreatePayload("quiz", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            using var client = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
            return await client.PostAsJsonAsync(
                $"/api/v1/review/revisions/{rev!.RevisionId}/approve",
                new { comments = $"Race {i}" });
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.NoContent).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(5);

        using var verifyDb = GetDbContext();
        (await verifyDb.Quizzes.AsNoTracking().CountAsync(q => q.LessonId == prereqs.LessonId && q.Title == $"Quiz {token}"))
            .Should().Be(1);
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == rev!.RevisionId))
            .Should().Be(1);
        (await verifyDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == rev!.RevisionId))
            .Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentSoftDelete_AndRestore_WriteSingleAuditRowEach()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "race_del");
            var prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
            lessonId = prereqs.LessonId;
        }

        var deleteResponses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(adminId, "admin");
            return await client.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        }));

        deleteResponses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NoContent);

        var restoreResponses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(adminId, "admin");
            return await client.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null);
        }));

        restoreResponses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NoContent);

        await using var verifyDb = GetDbContext();
        (await verifyDb.AuditLogs.AsNoTracking()
                .CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_SOFT_DELETED" && a.Details!.Contains(lessonId.ToString())))
            .Should().Be(1, "advisory lock must ensure concurrent soft deletes emit at most one audit entry");
        (await verifyDb.AuditLogs.AsNoTracking()
                .CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_RESTORED" && a.Details!.Contains(lessonId.ToString())))
            .Should().Be(1, "advisory lock must ensure concurrent restores emit at most one audit entry");
    }
}
