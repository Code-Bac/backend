using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class IdempotencyTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public IdempotencyTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    [Fact]
    public async Task ExerciseSubmit_Replay_ReturnsOriginalResponse()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, exercise) = await CreateLessonWithExerciseAsync(db, withExercise: true);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var payload = new SubmitExerciseRequest("a = int(input())\nb = int(input())\nprint(a + b)");
        var key = $"ex-{Guid.NewGuid():N}";

        var first = await SendPostWithKeyAsync(client, $"/api/v1/exercises/{exercise.Id}/submit", key, payload);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstBody = await first.Content.ReadAsStringAsync();

        var second = await SendPostWithKeyAsync(client, $"/api/v1/exercises/{exercise.Id}/submit", key, payload);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondBody = await second.Content.ReadAsStringAsync();

        secondBody.Should().Be(firstBody);

        var firstDto = JsonSerializer.Deserialize<SubmissionResultDto>(firstBody, TestJson.Options)!;
        firstDto.IsCorrect.Should().BeTrue();
        firstDto.PointsAwarded.Should().Be(20);
        firstDto.AttemptNumber.Should().Be(1);

        await using var verifyDb = GetDbContext();
        (await verifyDb.ExerciseSubmissions.CountAsync(s => s.StudentId == studentId && s.ExerciseId == exercise.Id))
            .Should().Be(1, "replaying the same Idempotency-Key must not create a second submission");
        (await verifyDb.PointsTransactions.CountAsync(p => p.StudentId == studentId && p.Reason == $"exercise:{exercise.Id}"))
            .Should().Be(1);
        (await verifyDb.StudentProfiles.SingleAsync(p => p.StudentId == studentId)).TotalPoints
            .Should().Be(30, "20 exercise points + 10 lesson completion bonus, awarded once");
    }

    [Fact]
    public async Task QuizSubmit_Replay_DoesNotDoubleAward()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (lesson, _) = await CreateLessonWithExerciseAsync(db, withExercise: false);
        var (quiz, question, correctOptId) = await CreateQuizWithOneQuestionAsync(db, lesson.Id);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var startResp = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startDto = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        var attemptId = startDto!.AttemptId;

        var payload = new QuizSubmitRequest([new QuizSubmittedAnswerDto(question.Id, correctOptId)]);
        var key = $"quiz-{Guid.NewGuid():N}";

        var first = await SendPostWithKeyAsync(client, $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/submit", key, payload);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstBody = await first.Content.ReadAsStringAsync();

        var second = await SendPostWithKeyAsync(client, $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/submit", key, payload);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondBody = await second.Content.ReadAsStringAsync();

        secondBody.Should().Be(firstBody);
        var resultDto = JsonSerializer.Deserialize<QuizSubmissionResultDto>(secondBody, TestJson.Options)!;
        resultDto.PointsAwarded.Should().Be(5);
        resultDto.CorrectCount.Should().Be(1);

        await using var verifyDb = GetDbContext();
        (await verifyDb.PointsTransactions.CountAsync(p => p.StudentId == studentId && p.Reason == $"quizq:{quiz.Id}:{question.Id}"))
            .Should().Be(1);
        (await verifyDb.StudentProfiles.SingleAsync(p => p.StudentId == studentId)).TotalPoints.Should().Be(5);
    }

    [Fact]
    public async Task SameKey_DifferentPayload_Returns409()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, exercise) = await CreateLessonWithExerciseAsync(db, withExercise: true);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var key = $"conflict-{Guid.NewGuid():N}";

        var first = await SendPostWithKeyAsync(
            client,
            $"/api/v1/exercises/{exercise.Id}/submit",
            key,
            new SubmitExerciseRequest("a = int(input())\nb = int(input())\nprint(a + b)"));
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var conflict = await SendPostWithKeyAsync(
            client,
            $"/api/v1/exercises/{exercise.Id}/submit",
            key,
            new SubmitExerciseRequest("print(999)"));
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        conflict.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be("IDEMPOTENCY_KEY_REUSED");

        await using var verifyDb = GetDbContext();
        (await verifyDb.ExerciseSubmissions.CountAsync(s => s.StudentId == studentId && s.ExerciseId == exercise.Id))
            .Should().Be(1, "a conflicting key reuse must not execute or consume a second attempt");
    }

    [Fact]
    public async Task ConcurrentDuplicates_OneSideEffect()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, exercise) = await CreateLessonWithExerciseAsync(db, withExercise: true);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var key = $"race-idem-{Guid.NewGuid():N}";
        var payload = new SubmitExerciseRequest("a = int(input())\nb = int(input())\nprint(a + b)");

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            SendPostWithKeyAsync(client, $"/api/v1/exercises/{exercise.Id}/submit", key, payload)));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));
        bodies.Distinct().Should().HaveCount(1, "every duplicate concurrent response must match the single executed submission");

        await using var verifyDb = GetDbContext();
        (await verifyDb.ExerciseSubmissions.CountAsync(s => s.StudentId == studentId && s.ExerciseId == exercise.Id))
            .Should().Be(1, "ten concurrent duplicates with the same Idempotency-Key must produce exactly one submission");
        (await verifyDb.PointsTransactions.CountAsync(p => p.StudentId == studentId && p.Reason == $"exercise:{exercise.Id}"))
            .Should().Be(1);
        (await verifyDb.StudentProfiles.SingleAsync(p => p.StudentId == studentId)).TotalPoints
            .Should().Be(30, "20 exercise points + 10 lesson completion bonus, awarded once");
    }

    [Fact]
    public async Task MockExamSubmitAndLessonProgress_Replay_DoNotDoubleAwardOrFail()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (lesson, _) = await CreateLessonWithExerciseAsync(db, withExercise: false);
        var (exam, question, correctOptId) = await CreateExamWithOneQuestionAsync(db, lesson);

        var client = _factory.CreateAuthenticatedClient(studentId);

        // 1. Mock exam submit replay
        var startResp = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startDto = await startResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        var examKey = $"exam-{Guid.NewGuid():N}";
        var examPayload = new MockExamSubmitRequest([new MockExamSubmittedAnswerDto(question.Id, correctOptId)]);

        var examFirst = await SendPostWithKeyAsync(client, $"/api/v1/mock-exams/{exam.Id}/attempts/{startDto!.AttemptId}/submit", examKey, examPayload);
        examFirst.StatusCode.Should().Be(HttpStatusCode.OK);
        var examFirstBody = await examFirst.Content.ReadAsStringAsync();

        var examReplay = await SendPostWithKeyAsync(client, $"/api/v1/mock-exams/{exam.Id}/attempts/{startDto.AttemptId}/submit", examKey, examPayload);
        examReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await examReplay.Content.ReadAsStringAsync()).Should().Be(examFirstBody);

        // 2. Manual lesson completion replay
        var lessonKey = $"lesson-{Guid.NewGuid():N}";
        var lessonPayload = new { status = "Completed" };

        var lessonFirst = await SendPatchWithKeyAsync(client, $"/api/v1/lessons/{lesson.Id}/progress", lessonKey, lessonPayload);
        lessonFirst.StatusCode.Should().Be(HttpStatusCode.OK);
        var lessonFirstBody = await lessonFirst.Content.ReadAsStringAsync();

        var lessonReplay = await SendPatchWithKeyAsync(client, $"/api/v1/lessons/{lesson.Id}/progress", lessonKey, lessonPayload);
        lessonReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await lessonReplay.Content.ReadAsStringAsync()).Should().Be(lessonFirstBody);

        await using var verifyDb = GetDbContext();
        (await verifyDb.StudentProfiles.SingleAsync(p => p.StudentId == studentId)).TotalPoints.Should().Be(15);
    }

    [Fact]
    public async Task CleanupExpired_RemovesOldRecordsAndRetainsFresh()
    {
        await using var db = GetDbContext();
        var expiredId = Guid.NewGuid();
        var freshId = Guid.NewGuid();

        db.IdempotencyRecords.AddRange(
            new IdempotencyRecord
            {
                Id = expiredId,
                Scope = $"cleanup:{expiredId:N}",
                Key = "old-key",
                RequestHash = new string('a', 64),
                StatusCode = 200,
                ResponseBody = "{}",
                CreatedAt = DateTime.UtcNow.AddHours(-48)
            },
            new IdempotencyRecord
            {
                Id = freshId,
                Scope = $"cleanup:{freshId:N}",
                Key = "fresh-key",
                RequestHash = new string('b', 64),
                StatusCode = 200,
                ResponseBody = "{}",
                CreatedAt = DateTime.UtcNow.AddMinutes(-5)
            });
        await db.SaveChangesAsync();

        using var scope = _factory.Services.CreateScope();
        var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyService>();
        var deleted = await idempotency.CleanupExpiredAsync();
        deleted.Should().BeGreaterThanOrEqualTo(1);

        await using var verifyDb = GetDbContext();
        (await verifyDb.IdempotencyRecords.AnyAsync(r => r.Id == expiredId)).Should().BeFalse();
        (await verifyDb.IdempotencyRecords.AnyAsync(r => r.Id == freshId)).Should().BeTrue();
    }

    private static Task<HttpResponseMessage> SendPostWithKeyAsync<T>(HttpClient client, string uri, string key, T payload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(payload, options: TestJson.Options)
        };
        req.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> SendPatchWithKeyAsync<T>(HttpClient client, string uri, string key, T payload)
    {
        var req = new HttpRequestMessage(HttpMethod.Patch, uri)
        {
            Content = JsonContent.Create(payload, options: TestJson.Options)
        };
        req.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(req);
    }

    private static async Task<Guid> CreateStudentAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"idem_student_{studentId:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"Idem Student {studentId:N}",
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
        await db.SaveChangesAsync();
        return studentId;
    }

    private static async Task<(Lesson Lesson, Exercise Exercise)> CreateLessonWithExerciseAsync(CodeBacDbContext db, bool withExercise)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"Idem Subject {suffix}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = $"Idem Unit {suffix}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = $"Idem Lesson {suffix}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        Exercise exercise = null!;
        if (withExercise)
        {
            exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "Idem Exercise",
                Description = "Sum two integers.",
                StarterCode = "",
                SolutionCode = "print(int(input()) + int(input()))",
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
        }

        await db.SaveChangesAsync();
        return (lesson, exercise);
    }

    private static async Task<(Quiz Quiz, Question Question, Guid CorrectOptionId)> CreateQuizWithOneQuestionAsync(
        CodeBacDbContext db,
        Guid lessonId)
    {
        var q = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            QuestionText = "2 + 2 = ?",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = DateTime.UtcNow
        };
        var correctOpt = new AnswerOption { Id = Guid.NewGuid(), QuestionId = q.Id, OptionText = "4", IsCorrect = true, CreatedAt = DateTime.UtcNow };
        var wrongOpt = new AnswerOption { Id = Guid.NewGuid(), QuestionId = q.Id, OptionText = "5", IsCorrect = false, CreatedAt = DateTime.UtcNow };
        var quiz = new Quiz { Id = Guid.NewGuid(), LessonId = lessonId, Title = "Idem Quiz", MaxAttempts = 3, ScorePolicy = "Highest", CreatedAt = DateTime.UtcNow };
        db.Questions.Add(q);
        db.AnswerOptions.AddRange(correctOpt, wrongOpt);
        db.Quizzes.Add(quiz);
        db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = q.Id, OrderIndex = 1 });
        await db.SaveChangesAsync();
        return (quiz, q, correctOpt.Id);
    }

    private static async Task<(MockExam Exam, Question Question, Guid CorrectOptionId)> CreateExamWithOneQuestionAsync(
        CodeBacDbContext db,
        Lesson lesson)
    {
        var unit = await db.Units.FirstAsync(u => u.Id == lesson.UnitId);
        var q = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = "3 + 3 = ?",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = DateTime.UtcNow
        };
        var correctOpt = new AnswerOption { Id = Guid.NewGuid(), QuestionId = q.Id, OptionText = "6", IsCorrect = true, CreatedAt = DateTime.UtcNow };
        var wrongOpt = new AnswerOption { Id = Guid.NewGuid(), QuestionId = q.Id, OptionText = "7", IsCorrect = false, CreatedAt = DateTime.UtcNow };
        var exam = new MockExam
        {
            Id = Guid.NewGuid(),
            SubjectId = unit.SubjectId,
            Title = "Idem Mock Exam",
            DurationMinutes = 30,
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        db.Questions.Add(q);
        db.AnswerOptions.AddRange(correctOpt, wrongOpt);
        db.MockExams.Add(exam);
        db.MockExamQuestions.Add(new MockExamQuestion { ExamId = exam.Id, QuestionId = q.Id, OrderIndex = 1 });
        await db.SaveChangesAsync();
        return (exam, q, correctOpt.Id);
    }
}

