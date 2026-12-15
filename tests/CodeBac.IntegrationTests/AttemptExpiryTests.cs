using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.BackgroundJobs;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AttemptExpiryTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AttemptExpiryTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private AsyncServiceScope CreateDbScope(out CodeBacDbContext db)
    {
        var scope = _factory.Services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        return scope;
    }

    private Task<(int QuizzesSealed, int MockExamsSealed)> RunExpirationWorkerOnceAsync()
    {
        var worker = ActivatorUtilities.CreateInstance<AttemptExpirationWorker>(_factory.Services);
        return worker.SealExpiredAttemptsAsync();
    }

    private async Task<(Guid StudentId, Quiz Quiz, QuizAttempt Abandoned)> SeedAbandonedQuizAsync(
        CodeBacDbContext db,
        int attemptNumber = 1,
        int maxAttempts = 3)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b6_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "B6 Student",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "B6 Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "B6 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "B6 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "B6 Expiry Quiz",
            MaxAttempts = maxAttempts,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Quizzes.Add(quiz);

        var qIds = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var q = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                QuestionText = $"B6 Question {i + 1}",
                QuestionType = "MultipleChoice",
                Difficulty = "Medium",
                CreatedAt = DateTime.UtcNow
            };
            for (var o = 0; o < 2; o++)
            {
                q.Options.Add(new AnswerOption { Id = Guid.NewGuid(), OptionText = $"Opt {o}", IsCorrect = o == 0, CreatedAt = DateTime.UtcNow });
            }
            db.Questions.Add(q);
            db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = q.Id, OrderIndex = i + 1 });
            qIds.Add(q.Id);
        }

        var abandoned = new QuizAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            QuizId = quiz.Id,
            Status = QuizAttemptStatus.InProgress,
            AttemptNumber = attemptNumber,
            Score = 10,
            MaxScore = 25,
            StartedAt = DateTime.UtcNow.AddMinutes(-30),
            CreatedAt = DateTime.UtcNow.AddMinutes(-30)
        };
        db.QuizAttempts.Add(abandoned);

        foreach (var qId in qIds)
        {
            db.QuizAnswers.Add(new QuizAnswer
            {
                AttemptId = abandoned.Id,
                QuestionId = qId,
                SelectedOptionId = null,
                IsCorrect = false,
                CreatedAt = DateTime.UtcNow.AddMinutes(-30)
            });
        }

        await db.SaveChangesAsync();
        return (studentId, quiz, abandoned);
    }

    [Fact]
    public async Task AbandonedQuiz_Expires()
    {
        await using var scope = CreateDbScope(out var db);
        var (_, _, abandoned) = await SeedAbandonedQuizAsync(db);

        // No HTTP request made: worker seals abandoned quiz attempt automatically
        var (quizzesSealed, _) = await RunExpirationWorkerOnceAsync();
        quizzesSealed.Should().BeGreaterThanOrEqualTo(1);

        await using var verifyScope = CreateDbScope(out var verifyDb);
        var reloaded = await verifyDb.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == abandoned.Id);
        reloaded.Status.Should().Be(QuizAttemptStatus.Expired);
        reloaded.SubmittedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ScoreIsZero()
    {
        await using var scope = CreateDbScope(out var db);
        var (_, _, abandoned) = await SeedAbandonedQuizAsync(db);

        await RunExpirationWorkerOnceAsync();

        await using var verifyScope = CreateDbScope(out var verifyDb);
        var reloaded = await verifyDb.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == abandoned.Id);
        reloaded.Status.Should().Be(QuizAttemptStatus.Expired);
        reloaded.Score.Should().Be(0);
    }

    [Fact]
    public async Task QuotaIsConsumed()
    {
        await using var scope = CreateDbScope(out var db);
        var (studentId, quiz, _) = await SeedAbandonedQuizAsync(db, attemptNumber: 1, maxAttempts: 3);

        await RunExpirationWorkerOnceAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var nextStart = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        nextStart.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await nextStart.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        started!.AttemptNumber.Should().Be(2);
        started.AttemptsRemaining.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredAttempt_CannotSubmit()
    {
        await using var scope = CreateDbScope(out var db);
        var (studentId, quiz, abandoned) = await SeedAbandonedQuizAsync(db);

        await RunExpirationWorkerOnceAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{abandoned.Id}/submit",
            new QuizSubmitRequest([]),
            TestJson.Options);
        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.AttemptExpired);
    }

    [Fact]
    public async Task Worker_IsIdempotent()
    {
        await using var scope = CreateDbScope(out var db);
        var (_, _, abandoned) = await SeedAbandonedQuizAsync(db);

        var (quizzesSealedFirst, _) = await RunExpirationWorkerOnceAsync();
        quizzesSealedFirst.Should().BeGreaterThanOrEqualTo(1);

        await using var scopeAfterFirst = CreateDbScope(out var dbAfterFirst);
        var firstState = await dbAfterFirst.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == abandoned.Id);
        firstState.Status.Should().Be(QuizAttemptStatus.Expired);

        var (quizzesSealedSecond, mockExamsSealedSecond) = await RunExpirationWorkerOnceAsync();
        quizzesSealedSecond.Should().Be(0, "idempotent sweep must not re-seal already expired attempts");
        mockExamsSealedSecond.Should().Be(0);

        await using var scopeAfterSecond = CreateDbScope(out var dbAfterSecond);
        var secondState = await dbAfterSecond.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == abandoned.Id);
        secondState.Status.Should().Be(QuizAttemptStatus.Expired);
        secondState.Score.Should().Be(0);
        secondState.SubmittedAt.Should().Be(firstState.SubmittedAt);
    }

    [Fact]
    public async Task AbandonedMockExam_ExpiresWithZeroScore_AndWorkerIsIdempotent()
    {
        await using var scope = CreateDbScope(out var db);
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b6_exam_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "B6 Exam Student",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "B6 Exam Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "B6 Exam Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "B6 Exam Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var question = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = "Exam Question 1",
            QuestionType = "MultipleChoice",
            Difficulty = "Medium",
            CreatedAt = DateTime.UtcNow
        };
        question.Options.Add(new AnswerOption { Id = Guid.NewGuid(), OptionText = "A", IsCorrect = true, CreatedAt = DateTime.UtcNow });
        question.Options.Add(new AnswerOption { Id = Guid.NewGuid(), OptionText = "B", IsCorrect = false, CreatedAt = DateTime.UtcNow });

        var exam = new MockExam
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            Title = "B6 Mock Exam",
            DurationMinutes = 30,
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        var abandoned = new MockExamAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExamId = exam.Id,
            Score = 15,
            StartedAt = DateTime.UtcNow.AddMinutes(-45),
            SubmittedAt = null,
            CreatedAt = DateTime.UtcNow.AddMinutes(-45)
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Questions.Add(question);
        db.MockExams.Add(exam);
        db.MockExamQuestions.Add(new MockExamQuestion { ExamId = exam.Id, QuestionId = question.Id, OrderIndex = 1 });
        db.MockExamAttempts.Add(abandoned);
        await db.SaveChangesAsync();

        var (_, mockExamsSealedFirst) = await RunExpirationWorkerOnceAsync();
        mockExamsSealedFirst.Should().BeGreaterThanOrEqualTo(1);

        await using var verifyScope = CreateDbScope(out var verifyDb);
        var sealedAttempt = await verifyDb.MockExamAttempts.AsNoTracking().SingleAsync(a => a.Id == abandoned.Id);
        sealedAttempt.SubmittedAt.Should().NotBeNull();
        sealedAttempt.Score.Should().Be(0);

        var (_, mockExamsSealedSecond) = await RunExpirationWorkerOnceAsync();
        mockExamsSealedSecond.Should().Be(0);

        // Consumed slot allows starting Attempt 2 with 1 remaining
        var client = _factory.CreateAuthenticatedClient(studentId);
        var startNext = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        startNext.StatusCode.Should().Be(HttpStatusCode.OK);
        var startDto = await startNext.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        startDto!.AttemptsUsed.Should().Be(2);
        startDto.AttemptsRemaining.Should().Be(1);
    }

    [Fact]
    public async Task GetAttempt_WhenOverdue_CommitsExpiryBefore409()
    {
        await using var scope = CreateDbScope(out var db);
        var (studentId, quiz, abandoned) = await SeedAbandonedQuizAsync(db);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{abandoned.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.AttemptExpired);

        await using var verifyScope = CreateDbScope(out var verifyDb);
        var reloaded = await verifyDb.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == abandoned.Id);
        reloaded.Status.Should().Be(QuizAttemptStatus.Expired);
        reloaded.Score.Should().Be(0);
        reloaded.SubmittedAt.Should().NotBeNull();
    }
}

