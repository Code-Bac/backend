using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SubmissionHistoryTests : IClassFixture<TestWebApplicationFactory>
{
    private const string HiddenInputSecret = "TOP_SECRET_HIDDEN_INPUT_C1";
    private const string HiddenOutputSecret = "TOP_SECRET_HIDDEN_OUTPUT_C1";
    private const string SolutionSecret = "TOP_SECRET_SOLUTION_CODE_C1";

    private readonly TestWebApplicationFactory _factory;

    public SubmissionHistoryTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OwnHistory_IsReturned()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);

        var t1 = DateTime.UtcNow.AddMinutes(-10);
        var t2 = DateTime.UtcNow.AddMinutes(-5);
        var sub1 = new ExerciseSubmission
        {
            StudentId = studentId,
            ExerciseId = exercise.Id,
            SubmittedCode = "print('attempt 1')",
            Status = SubmissionStatus.Completed,
            AttemptNumber = 1,
            IsCorrect = false,
            SubmittedAt = t1,
            CreatedAt = t1
        };
        var sub2 = new ExerciseSubmission
        {
            StudentId = studentId,
            ExerciseId = exercise.Id,
            SubmittedCode = "print('attempt 2')",
            Status = SubmissionStatus.Completed,
            AttemptNumber = 2,
            IsCorrect = true,
            AiFeedback = ExerciseSubmission.AiFeedbackPending,
            SubmittedAt = t2,
            CreatedAt = t2
        };
        db.ExerciseSubmissions.AddRange(sub1, sub2);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<SubmissionHistoryItemDto>>(TestJson.Options);
        page.Should().NotBeNull();
        page!.TotalCount.Should().Be(2);
        page.Items.Should().HaveCount(2);

        // Newest first
        page.Items[0].SubmissionId.Should().Be(sub2.Id);
        page.Items[0].AttemptNumber.Should().Be(2);
        page.Items[0].IsCorrect.Should().BeTrue();
        page.Items[0].SubmittedCode.Should().Be("print('attempt 2')");
        page.Items[0].ReviewState.Should().Be("pending");

        page.Items[1].SubmissionId.Should().Be(sub1.Id);
        page.Items[1].AttemptNumber.Should().Be(1);
        page.Items[1].IsCorrect.Should().BeFalse();
        page.Items[1].ReviewState.Should().Be("unavailable");

        // Single own submission detail endpoint also succeeds
        var detailResp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions/{sub2.Id}");
        detailResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await detailResp.Content.ReadFromJsonAsync<SubmissionHistoryItemDto>(TestJson.Options);
        detail!.SubmissionId.Should().Be(sub2.Id);
    }

    [Fact]
    public async Task OtherStudent_Returns404()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentA = await SeedStudentAsync(db);
        var studentB = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);
        var deletedExercise = await SeedExerciseAsync(db, softDeleted: true);

        var subA = new ExerciseSubmission
        {
            StudentId = studentA,
            ExerciseId = exercise.Id,
            SubmittedCode = "print('student A secret code')",
            Status = SubmissionStatus.Completed,
            AttemptNumber = 1,
            IsCorrect = true,
            SubmittedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        db.ExerciseSubmissions.Add(subA);
        await db.SaveChangesAsync();

        var clientB = _factory.CreateAuthenticatedClient(studentB);

        // Another student's submission returns 404
        var otherSubResp = await clientB.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions/{subA.Id}");
        otherSubResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Student B's list for the same exercise never exposes Student A's submissions
        var listResp = await clientB.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var pageB = await listResp.Content.ReadFromJsonAsync<PagedResult<SubmissionHistoryItemDto>>(TestJson.Options);
        pageB!.Items.Should().BeEmpty();
        pageB.TotalCount.Should().Be(0);

        // Missing or soft-deleted exercise returns 404
        (await clientB.GetAsync($"/api/v1/exercises/{Guid.NewGuid()}/submissions"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/exercises/{deletedExercise.Id}/submissions"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task HiddenTestData_IsAbsent()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);

        var sub = new ExerciseSubmission
        {
            StudentId = studentId,
            ExerciseId = exercise.Id,
            SubmittedCode = "print(42)",
            Status = SubmissionStatus.Completed,
            AttemptNumber = 1,
            IsCorrect = false,
            SubmittedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        db.ExerciseSubmissions.Add(sub);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var listRaw = await (await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions"))
            .Content.ReadAsStringAsync();

        listRaw.Should().NotContain(HiddenInputSecret);
        listRaw.Should().NotContain(HiddenOutputSecret);
        listRaw.Should().NotContain(SolutionSecret);
        listRaw.Should().NotContain("testCaseResults");
        listRaw.Should().NotContain("expectedOutput");

        var detailRaw = await (await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions/{sub.Id}"))
            .Content.ReadAsStringAsync();
        detailRaw.Should().NotContain(HiddenInputSecret);
        detailRaw.Should().NotContain(HiddenOutputSecret);
        detailRaw.Should().NotContain(SolutionSecret);
    }

    [Fact]
    public async Task Pagination_IsApplied()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var exercise = await SeedExerciseAsync(db);

        var baseTime = DateTime.UtcNow.AddMinutes(-10);
        for (var i = 1; i <= 5; i++)
        {
            db.ExerciseSubmissions.Add(new ExerciseSubmission
            {
                StudentId = studentId,
                ExerciseId = exercise.Id,
                SubmittedCode = $"print({i})",
                Status = SubmissionStatus.Completed,
                AttemptNumber = i,
                IsCorrect = i == 5,
                SubmittedAt = baseTime.AddMinutes(i),
                CreatedAt = baseTime.AddMinutes(i)
            });
        }
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        // Page 1, size 2 -> attempts 5, 4
        var p1Resp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions?page=1&pageSize=2");
        p1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var p1 = await p1Resp.Content.ReadFromJsonAsync<PagedResult<SubmissionHistoryItemDto>>(TestJson.Options);
        p1!.TotalCount.Should().Be(5);
        p1.TotalPages.Should().Be(3);
        p1.HasNextPage.Should().BeTrue();
        p1.Items.Select(x => x.AttemptNumber).Should().Equal(5, 4);

        // Page 2, size 2 -> attempts 3, 2
        var p2Resp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions?page=2&pageSize=2");
        p2Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var p2 = await p2Resp.Content.ReadFromJsonAsync<PagedResult<SubmissionHistoryItemDto>>(TestJson.Options);
        p2!.Items.Select(x => x.AttemptNumber).Should().Equal(3, 2);

        // PageSize exceeding cap (100) returns 400 validation error
        var invalidCap = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions?page=1&pageSize=101");
        invalidCap.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Page < 1 returns 400 validation error
        var invalidPage = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/submissions?page=0&pageSize=10");
        invalidPage.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c1_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C1 Student {id:N}",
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
            TitleAr = "مادة C1",
            TitleEn = $"C1 Subject {Guid.NewGuid():N}",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = "وحدة C1",
            TitleEn = "C1 Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = "درس C1",
            TitleEn = "C1 Lesson",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var exercise = new Exercise
        {
            LessonId = lesson.Id,
            Title = "C1 Exercise",
            Description = "History test exercise",
            SolutionCode = SolutionSecret,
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
        db.ExerciseTestCases.AddRange(
            new ExerciseTestCase
            {
                ExerciseId = exercise.Id,
                Input = "1",
                ExpectedOutput = "1",
                IsHidden = false,
                OrderIndex = 1
            },
            new ExerciseTestCase
            {
                ExerciseId = exercise.Id,
                Input = HiddenInputSecret,
                ExpectedOutput = HiddenOutputSecret,
                IsHidden = true,
                OrderIndex = 2
            });
        await db.SaveChangesAsync();
        return exercise;
    }
}

