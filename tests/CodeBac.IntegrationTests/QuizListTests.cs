using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class QuizListTests : IClassFixture<TestWebApplicationFactory>
{
    private const string SecretExplanation = "SECRET_QUIZ_EXPLANATION_C5";
    private const string SecretCorrectOption = "SECRET_CORRECT_OPTION_C5";

    private readonly TestWebApplicationFactory _factory;

    public QuizListTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FilterByLesson()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (unit1, lesson1, quiz1) = await SeedQuizAsync(db, "Highest");
        var (_, lesson2, quiz2) = await SeedQuizAsync(db, "Highest", existingUnit: unit1);
        var (_, _, deletedQuiz) = await SeedQuizAsync(db, "Highest", existingUnit: unit1, existingLesson: lesson1, softDeletedQuiz: true);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var resp = await client.GetAsync($"/api/v1/quizzes?lessonId={lesson1.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await resp.Content.ReadFromJsonAsync<PagedResult<QuizListItemDto>>(TestJson.Options);

        page.Should().NotBeNull();
        page!.Items.Should().ContainSingle(q => q.Id == quiz1.Id);
        page.Items.Should().NotContain(q => q.Id == quiz2.Id);
        page.Items.Should().NotContain(q => q.Id == deletedQuiz.Id);

        // Combined lessonId + matching unitId
        var combinedMatch = await (await client.GetAsync($"/api/v1/quizzes?lessonId={lesson1.Id}&unitId={unit1.Id}"))
            .Content.ReadFromJsonAsync<PagedResult<QuizListItemDto>>(TestJson.Options);
        combinedMatch!.Items.Should().ContainSingle(q => q.Id == quiz1.Id);

        // Combined lessonId + mismatched unitId -> empty
        var combinedMismatch = await (await client.GetAsync($"/api/v1/quizzes?lessonId={lesson2.Id}&unitId={Guid.NewGuid()}"))
            .Content.ReadFromJsonAsync<PagedResult<QuizListItemDto>>(TestJson.Options);
        combinedMismatch!.Items.Should().BeEmpty();

        // Pagination cap enforcement
        (await client.GetAsync($"/api/v1/quizzes?unitId={unit1.Id}&page=1&pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync($"/api/v1/quizzes?unitId={unit1.Id}&page=0&pageSize=10"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task FilterByUnit()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (unitA, _, quizA1) = await SeedQuizAsync(db, "Highest");
        var (_, _, quizA2) = await SeedQuizAsync(db, "Latest", existingUnit: unitA);
        var (_, _, quizB) = await SeedQuizAsync(db, "Highest");

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/quizzes?unitId={unitA.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<QuizListItemDto>>(TestJson.Options);
        page.Should().NotBeNull();
        page!.Items.Select(q => q.Id).Should().BeEquivalentTo([quizA1.Id, quizA2.Id]);
        page.Items.Should().NotContain(q => q.Id == quizB.Id);
    }

    [Fact]
    public async Task QuotaDisplay()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (unit, _, highestQuiz) = await SeedQuizAsync(db, "Highest", maxAttempts: 3);
        var (_, _, latestQuiz) = await SeedQuizAsync(db, "Latest", maxAttempts: 3, existingUnit: unit);

        var now = DateTime.UtcNow;
        // Highest quiz: attempt 1 scored 80, attempt 2 scored 40 -> Highest official = 80, Latest = 40, used = 2/3
        db.QuizAttempts.AddRange(
            new QuizAttempt
            {
                StudentId = studentId,
                QuizId = highestQuiz.Id,
                AttemptNumber = 1,
                Score = 80m,
                MaxScore = 100,
                Status = QuizAttemptStatus.Submitted,
                StartedAt = now.AddMinutes(-20),
                SubmittedAt = now.AddMinutes(-15)
            },
            new QuizAttempt
            {
                StudentId = studentId,
                QuizId = highestQuiz.Id,
                AttemptNumber = 2,
                Score = 40m,
                MaxScore = 100,
                Status = QuizAttemptStatus.Submitted,
                StartedAt = now.AddMinutes(-10),
                SubmittedAt = now.AddMinutes(-5)
            });

        var expiredAttempt = new QuizAttempt
        {
            StudentId = studentId,
            QuizId = latestQuiz.Id,
            AttemptNumber = 3,
            Score = 0m,
            MaxScore = 100,
            Status = QuizAttemptStatus.InProgress,
            StartedAt = now.AddMinutes(-10)
        };
        expiredAttempt.MarkExpired(now.AddMinutes(-5));

        // Latest quiz: attempt 1 scored 90, attempt 2 scored 50, attempt 3 expired (with non-null SubmittedAt) -> Latest official = 50, Best = 90, used = 3/3
        db.QuizAttempts.AddRange(
            new QuizAttempt
            {
                StudentId = studentId,
                QuizId = latestQuiz.Id,
                AttemptNumber = 1,
                Score = 90m,
                MaxScore = 100,
                Status = QuizAttemptStatus.Submitted,
                StartedAt = now.AddMinutes(-30),
                SubmittedAt = now.AddMinutes(-25)
            },
            new QuizAttempt
            {
                StudentId = studentId,
                QuizId = latestQuiz.Id,
                AttemptNumber = 2,
                Score = 50m,
                MaxScore = 100,
                Status = QuizAttemptStatus.Submitted,
                StartedAt = now.AddMinutes(-20),
                SubmittedAt = now.AddMinutes(-15)
            },
            expiredAttempt);

        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/quizzes?unitId={unit.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await resp.Content.ReadFromJsonAsync<PagedResult<QuizListItemDto>>(TestJson.Options);

        var highDto = page!.Items.Single(q => q.Id == highestQuiz.Id);
        highDto.MaxAttempts.Should().Be(3);
        highDto.AttemptsUsed.Should().Be(2);
        highDto.AttemptsRemaining.Should().Be(1);
        highDto.ScorePolicy.Should().Be("Highest");
        highDto.BestScore.Should().Be(80m);
        highDto.LatestScore.Should().Be(40m);
        highDto.CountedScore.Should().Be(80m);

        var latestDto = page.Items.Single(q => q.Id == latestQuiz.Id);
        latestDto.MaxAttempts.Should().Be(3);
        latestDto.AttemptsUsed.Should().Be(3);
        latestDto.AttemptsRemaining.Should().Be(0);
        latestDto.ScorePolicy.Should().Be("Latest");
        latestDto.BestScore.Should().Be(90m);
        latestDto.LatestScore.Should().Be(50m);
        latestDto.CountedScore.Should().Be(50m);
    }

    [Fact]
    public async Task NoAnswerKeys()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (_, lesson, _) = await SeedQuizAsync(db, "Highest");

        var client = _factory.CreateAuthenticatedClient(studentId);
        var raw = await (await client.GetAsync($"/api/v1/quizzes?lessonId={lesson.Id}"))
            .Content.ReadAsStringAsync();

        raw.Should().NotContain(SecretExplanation);
        raw.Should().NotContain(SecretCorrectOption);
        raw.Should().NotContain("isCorrect");
        raw.Should().NotContain("correctOption");
    }

    [Fact]
    public async Task StartRouteAlias()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentA = await SeedStudentAsync(db);
        var studentB = await SeedStudentAsync(db);
        var (_, _, quiz) = await SeedQuizAsync(db, "Highest");

        var clientA = _factory.CreateAuthenticatedClient(studentA);
        var clientB = _factory.CreateAuthenticatedClient(studentB);

        // Spec route: POST /api/v1/quizzes/{id}/attempts creates exactly one attempt (with Idempotency-Key)
        var idemKey = $"quiz-alias-{Guid.NewGuid():N}";
        using var reqA1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/quizzes/{quiz.Id}/attempts");
        reqA1.Headers.Add("Idempotency-Key", idemKey);
        var attemptsResp = await clientA.SendAsync(reqA1);
        attemptsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedA = await attemptsResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        startedA.Should().NotBeNull();
        startedA!.AttemptNumber.Should().Be(1);

        // Replaying with the same Idempotency-Key on /start returns the same attempt without creating another
        using var reqAIdem = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/quizzes/{quiz.Id}/start");
        reqAIdem.Headers.Add("Idempotency-Key", idemKey);
        var replayResp = await clientA.SendAsync(reqAIdem);
        replayResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayedA = await replayResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        replayedA!.AttemptId.Should().Be(startedA.AttemptId);

        // Calling /start without Idempotency-Key while attempt from /attempts is active rejects with 409 ACTIVE_ATTEMPT_EXISTS
        var secondA = await clientA.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        secondA.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Legacy alias: POST /api/v1/quizzes/{id}/start creates exactly one attempt for studentB
        var startResp = await clientB.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedB = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        startedB.Should().NotBeNull();
        startedB!.AttemptNumber.Should().Be(1);

        // Calling /attempts while /start attempt is active also rejects with 409
        (await clientB.PostAsync($"/api/v1/quizzes/{quiz.Id}/attempts", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.QuizAttempts.CountAsync(a => a.QuizId == quiz.Id && a.StudentId == studentA)).Should().Be(1);
        (await verifyDb.QuizAttempts.CountAsync(a => a.QuizId == quiz.Id && a.StudentId == studentB)).Should().Be(1);
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c5_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C5 Student {id:N}",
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

    private static async Task<(Unit Unit, Lesson Lesson, Quiz Quiz)> SeedQuizAsync(
        CodeBacDbContext db,
        string scorePolicy,
        int maxAttempts = 3,
        Unit? existingUnit = null,
        Lesson? existingLesson = null,
        bool softDeletedQuiz = false)
    {
        Unit unit;
        if (existingUnit is not null)
        {
            unit = existingUnit;
        }
        else
        {
            var subject = new Subject
            {
                TitleAr = "مادة C5",
                TitleEn = $"C5 Subject {Guid.NewGuid():N}",
                CreatedAt = DateTime.UtcNow
            };
            unit = new Unit
            {
                SubjectId = subject.Id,
                TitleAr = "وحدة C5",
                TitleEn = $"C5 Unit {Guid.NewGuid():N}",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Subjects.Add(subject);
            db.Units.Add(unit);
        }

        Lesson lesson;
        if (existingLesson is not null)
        {
            lesson = existingLesson;
        }
        else
        {
            lesson = new Lesson
            {
                UnitId = unit.Id,
                TitleAr = "درس C5",
                TitleEn = $"C5 Lesson {Guid.NewGuid():N}",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(lesson);
        }

        var quiz = new Quiz
        {
            LessonId = lesson.Id,
            Title = $"C5 Quiz {Guid.NewGuid():N}",
            MaxAttempts = maxAttempts,
            ScorePolicy = scorePolicy,
            IsDeleted = softDeletedQuiz,
            DeletedAt = softDeletedQuiz ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        db.Quizzes.Add(quiz);

        var question = new Question
        {
            LessonId = lesson.Id,
            QuestionText = "What is 1 + 1?",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            Explanation = SecretExplanation,
            CreatedAt = DateTime.UtcNow
        };
        question.Options.Add(new AnswerOption { OptionText = SecretCorrectOption, IsCorrect = true, CreatedAt = DateTime.UtcNow });
        question.Options.Add(new AnswerOption { OptionText = "Wrong Option", IsCorrect = false, CreatedAt = DateTime.UtcNow });
        db.Questions.Add(question);
        db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = question.Id, OrderIndex = 1 });

        await db.SaveChangesAsync();
        return (unit, lesson, quiz);
    }
}

