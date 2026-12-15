using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ExerciseStateTests : IClassFixture<TestWebApplicationFactory>
{
    private const string HiddenSecretInput = "SECRET_HIDDEN_INPUT_98765\n";
    private const string HiddenSecretExpected = "SECRET_HIDDEN_OUTPUT_54321";

    private readonly TestWebApplicationFactory _factory;

    public ExerciseStateTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    [Fact]
    public async Task Transitions_NotStarted_To_InProgress_To_Solved_AndSolvedIsImmutable()
    {
        await using var db = GetDbContext();
        var (studentId, exercise) = await SeedStudentAndExerciseAsync(db, includeHints: true);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // 1. NotStarted
        var initial = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        initial!.Status.Should().Be(nameof(ExerciseState.NotStarted));
        initial.SubmissionsUsed.Should().Be(0);
        initial.SubmissionsRemaining.Should().Be(5);
        initial.HintsUsed.Should().Be(0);
        initial.IsSolved.Should().BeFalse();

        // 2. Wrong submission -> InProgress
        var wrongResp = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", new SubmitExerciseRequest("print('wrong')"));
        wrongResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var wrongDto = await wrongResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        wrongDto!.IsCorrect.Should().BeFalse();
        wrongDto.ExerciseStatus.Should().Be(nameof(ExerciseState.InProgress));

        // Consume one hint -> hintsUsed becomes 1
        var hintResp = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        hintResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var inProgress = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        inProgress!.Status.Should().Be(nameof(ExerciseState.InProgress));
        inProgress.SubmissionsUsed.Should().Be(1);
        inProgress.SubmissionsRemaining.Should().Be(4);
        inProgress.HintsUsed.Should().Be(1);

        // Solution still locked in InProgress
        (await client.GetAsync($"/api/v1/exercises/{exercise.Id}/solution")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. Correct submission -> Solved
        var solveResp = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", new SubmitExerciseRequest("s = input().strip()\nprint('SECRET_HIDDEN_OUTPUT_54321' if s == 'SECRET_HIDDEN_INPUT_98765' else s)"));
        solveResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var solveDto = await solveResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        solveDto!.IsCorrect.Should().BeTrue();
        solveDto.ExerciseStatus.Should().Be(nameof(ExerciseState.Solved));
        solveDto.PointsAwarded.Should().Be(20);

        // 4. Subsequent wrong submission MUST keep status Solved (immutable)
        var afterSolveWrong = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", new SubmitExerciseRequest("print('oops')"));
        afterSolveWrong.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterSolveDto = await afterSolveWrong.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        afterSolveDto!.IsCorrect.Should().BeFalse();
        afterSolveDto.ExerciseStatus.Should().Be(nameof(ExerciseState.Solved));

        var finalDetail = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        finalDetail!.Status.Should().Be(nameof(ExerciseState.Solved));
        finalDetail.IsSolved.Should().BeTrue();
        finalDetail.SubmissionsUsed.Should().Be(3);
    }

    [Fact]
    public async Task FiveFailures_TransitionsTo_Attempted_UnlocksSolution_AndSixthReturns409()
    {
        await using var db = GetDbContext();
        var (studentId, exercise) = await SeedStudentAndExerciseAsync(db, includeHints: false);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Pre-seed 4 failed attempts so the 5th is executed live through POST /submit
        for (var i = 1; i <= 4; i++)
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

        // 5th failing submission -> Attempted
        var fifthResp = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", new SubmitExerciseRequest("print('still wrong')"));
        fifthResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var fifthDto = await fifthResp.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
        fifthDto!.IsCorrect.Should().BeFalse();
        fifthDto.PointsAwarded.Should().Be(0);
        fifthDto.SubmissionsRemaining.Should().Be(0);
        fifthDto.ExerciseStatus.Should().Be(nameof(ExerciseState.Attempted));

        var detail = await client.GetFromJsonAsync<ExerciseDetailDto>($"/api/v1/exercises/{exercise.Id}", TestJson.Options);
        detail!.Status.Should().Be(nameof(ExerciseState.Attempted));
        detail.IsSolved.Should().BeFalse();
        detail.SubmissionsUsed.Should().Be(5);
        detail.SubmissionsRemaining.Should().Be(0);

        // Reference solution unlocked via Attempted
        var solutionResp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}/solution");
        solutionResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var solution = await solutionResp.Content.ReadFromJsonAsync<ReferenceSolutionDto>(TestJson.Options);
        solution!.SolutionCode.Should().Be(exercise.SolutionCode);

        // 6th submission -> 409 ATTEMPT_LIMIT_REACHED and consumes no attempt
        var sixthResp = await client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", new SubmitExerciseRequest("print(input().strip())"));
        sixthResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        sixthResp.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var doc = JsonDocument.Parse(await sixthResp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AttemptLimitReached);

        await using var verifyDb = GetDbContext();
        (await verifyDb.ExerciseSubmissions.CountAsync(s => s.StudentId == studentId && s.ExerciseId == exercise.Id))
            .Should().Be(5, "sixth submission must not consume or persist an attempt");
    }

    [Fact]
    public async Task HiddenTestData_NeverAppearsInResponses()
    {
        await using var db = GetDbContext();
        var (studentId, exercise) = await SeedStudentAndExerciseAsync(db, includeHints: false);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var getRaw = await (await client.GetAsync($"/api/v1/exercises/{exercise.Id}")).Content.ReadAsStringAsync();
        getRaw.Should().NotContain(HiddenSecretInput.Trim());
        getRaw.Should().NotContain(HiddenSecretExpected);

        var submitRaw = await (await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest("s = input().strip()\nprint('SECRET_HIDDEN_OUTPUT_54321' if s == 'SECRET_HIDDEN_INPUT_98765' else s)"))).Content.ReadAsStringAsync();

        submitRaw.Should().NotContain(HiddenSecretInput.Trim());
        submitRaw.Should().NotContain(HiddenSecretExpected);

        var failingSubmitRaw = await (await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exercise.Id}/submit",
            new SubmitExerciseRequest("raise ValueError('HIDDEN_ERR_CHECK')"))).Content.ReadAsStringAsync();

        failingSubmitRaw.Should().NotContain(HiddenSecretInput.Trim());
        failingSubmitRaw.Should().NotContain(HiddenSecretExpected);
        // Hidden test case must have null error/actual/expected even on runtime error
        using var submitDoc = JsonDocument.Parse(failingSubmitRaw);
        var hiddenTc = submitDoc.RootElement.GetProperty("testCaseResults")
            .EnumerateArray()
            .Single(tc => tc.GetProperty("isHidden").GetBoolean());
        hiddenTc.GetProperty("actualOutput").ValueKind.Should().Be(JsonValueKind.Null);
        hiddenTc.GetProperty("expectedOutput").ValueKind.Should().Be(JsonValueKind.Null);
        hiddenTc.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static async Task<(Guid StudentId, Exercise Exercise)> SeedStudentAndExerciseAsync(
        CodeBacDbContext db,
        bool includeHints)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            FullName = "Exercise State Student",
            Email = $"exstate_{studentId:N}@codebac.test",
            Role = UserRole.Student,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var suffix = Guid.NewGuid().ToString("N");
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"Ex Subject {suffix}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = $"Ex Unit {suffix}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = $"Ex Lesson {suffix}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Echo Input",
            Description = "Read a line and print it.",
            StarterCode = "",
            SolutionCode = "s = input().strip()\nprint('SECRET_HIDDEN_OUTPUT_54321' if s == 'SECRET_HIDDEN_INPUT_98765' else s)",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.ExerciseTestCases.AddRange(
            new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "VISIBLE_IN\n",
                ExpectedOutput = "VISIBLE_IN",
                IsHidden = false,
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            },
            new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = HiddenSecretInput,
                ExpectedOutput = HiddenSecretExpected,
                IsHidden = true,
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            });

        if (includeHints)
        {
            db.Hints.Add(new Hint
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                HintNumber = 1,
                Content = "Read one line with input().",
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        return (studentId, exercise);
    }
}

