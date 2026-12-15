using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class QuizPolicyTests : IClassFixture<TestWebApplicationFactory>
{
    private const int QuestionsPerAttempt = 5;
    private readonly TestWebApplicationFactory _factory;

    public QuizPolicyTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private async Task<Guid> CreateStudentAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b3_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "B3 Quiz Student",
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

    private async Task<(Lesson Lesson, Quiz Quiz, List<Question> Questions)> SeedQuizAsync(
        CodeBacDbContext db,
        string scorePolicy,
        int questionCount = 5,
        int maxAttempts = 3)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = $"Quiz ({scorePolicy})",
            MaxAttempts = maxAttempts,
            ScorePolicy = scorePolicy,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Quizzes.Add(quiz);

        var questions = new List<Question>();
        for (var i = 0; i < questionCount; i++)
        {
            var q = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                QuestionText = $"Question {i + 1}",
                QuestionType = "MultipleChoice",
                Difficulty = "Medium",
                CreatedAt = DateTime.UtcNow
            };
            for (var opt = 0; opt < 4; opt++)
            {
                q.Options.Add(new AnswerOption
                {
                    Id = Guid.NewGuid(),
                    OptionText = $"Option {opt + 1}",
                    IsCorrect = opt == 0,
                    CreatedAt = DateTime.UtcNow
                });
            }
            questions.Add(q);
            db.Questions.Add(q);
            db.QuizQuestions.Add(new QuizQuestion
            {
                QuizId = quiz.Id,
                QuestionId = q.Id,
                OrderIndex = i + 1
            });
        }

        await db.SaveChangesAsync();
        return (lesson, quiz, questions);
    }

    private static async Task<(QuizResultDto StartDto, List<Guid> AllocatedIds, Dictionary<Guid, Guid> CorrectByQ, Dictionary<Guid, Guid> WrongByQ)>
        StartQuizWithOptionsAsync(CodeBacDbContext db, HttpClient client, Guid quizId)
    {
        var startResp = await client.PostAsync($"/api/v1/quizzes/{quizId}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = (await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options))!;

        var allocatedIds = await db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == started.AttemptId)
            .OrderBy(a => a.QuestionId)
            .Select(a => a.QuestionId)
            .ToListAsync();

        var options = await db.AnswerOptions
            .AsNoTracking()
            .Where(o => allocatedIds.Contains(o.QuestionId))
            .ToListAsync();

        var correctByQ = options.Where(o => o.IsCorrect).ToDictionary(o => o.QuestionId, o => o.Id);
        var wrongByQ = options.Where(o => !o.IsCorrect).GroupBy(o => o.QuestionId).ToDictionary(g => g.Key, g => g.First().Id);

        return (started, allocatedIds, correctByQ, wrongByQ);
    }

    private static QuizSubmitRequest BuildAnswers(
        IReadOnlyList<Guid> allocatedIds,
        int correctCount,
        int wrongCount,
        IReadOnlyDictionary<Guid, Guid> correctByQ,
        IReadOnlyDictionary<Guid, Guid> wrongByQ)
    {
        var items = new List<QuizSubmittedAnswerDto>(allocatedIds.Count);
        for (var i = 0; i < allocatedIds.Count; i++)
        {
            var qId = allocatedIds[i];
            Guid? selected = i < correctCount
                ? correctByQ[qId]
                : i < correctCount + wrongCount
                    ? wrongByQ[qId]
                    : null;
            items.Add(new QuizSubmittedAnswerDto(qId, selected));
        }

        return new QuizSubmitRequest(items);
    }

    [Fact]
    public async Task Highest_ImprovedAttemptCounted()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 10);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Attempt 1: 2 of 5 correct -> score 10, countedScore 10, +10 pts
        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp1 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit",
            BuildAnswers(q1, correctCount: 2, wrongCount: 3, correct1, wrong1),
            TestJson.Options);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc1 = JsonDocument.Parse(await resp1.Content.ReadAsStringAsync()))
        {
            doc1.RootElement.GetProperty("score").GetDecimal().Should().Be(10);
            doc1.RootElement.GetProperty("countedScore").GetDecimal().Should().Be(10);
            doc1.RootElement.GetProperty("scorePolicy").GetString().Should().Be("Highest");
            doc1.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(10);
        }

        // Attempt 2: unseen questions Q6..Q10, 4 of 5 correct -> score 20 > 10 -> countedScore 20, +20 pts
        var (start2, q2, correct2, wrong2) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp2 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start2.AttemptId}/submit",
            BuildAnswers(q2, correctCount: 4, wrongCount: 1, correct2, wrong2),
            TestJson.Options);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync()))
        {
            doc2.RootElement.GetProperty("score").GetDecimal().Should().Be(20);
            doc2.RootElement.GetProperty("countedScore").GetDecimal().Should().Be(20);
            doc2.RootElement.GetProperty("scorePolicy").GetString().Should().Be("Highest");
            doc2.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(20);
            doc2.RootElement.TryGetProperty("weakTopics", out _).Should().BeTrue();
        }

        var profile = await db.StudentProfiles.AsNoTracking().SingleAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(30);
    }

    [Fact]
    public async Task Latest_LastAttemptCounted()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Latest", questionCount: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Attempt 1: all 5 correct -> score 25, countedScore 25, +25 pts
        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp1 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit",
            BuildAnswers(q1, correctCount: 5, wrongCount: 0, correct1, wrong1),
            TestJson.Options);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc1 = JsonDocument.Parse(await resp1.Content.ReadAsStringAsync()))
        {
            doc1.RootElement.GetProperty("countedScore").GetDecimal().Should().Be(25);
            doc1.RootElement.GetProperty("scorePolicy").GetString().Should().Be("Latest");
            doc1.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(25);
        }

        // Attempt 2: lower score 10 -> countedScore becomes 10, NO clawback (total stays 25)
        var (start2, q2, correct2, wrong2) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp2 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start2.AttemptId}/submit",
            BuildAnswers(q2, correctCount: 2, wrongCount: 3, correct2, wrong2),
            TestJson.Options);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync()))
        {
            doc2.RootElement.GetProperty("score").GetDecimal().Should().Be(10);
            doc2.RootElement.GetProperty("countedScore").GetDecimal().Should().Be(10);
            doc2.RootElement.GetProperty("scorePolicy").GetString().Should().Be("Latest");
            doc2.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(0);
        }

        var profile = await db.StudentProfiles.AsNoTracking().SingleAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(25);
    }

    [Fact]
    public async Task Retry_NoDoubleAward()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var body = BuildAnswers(q1, correctCount: 5, wrongCount: 0, correct1, wrong1);
        var key = Guid.NewGuid().ToString("N");

        using var req1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit")
        {
            Content = JsonContent.Create(body, options: TestJson.Options)
        };
        req1.Headers.Add("Idempotency-Key", key);
        var resp1 = await client.SendAsync(req1);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);

        using var reqRetry = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit")
        {
            Content = JsonContent.Create(body, options: TestJson.Options)
        };
        reqRetry.Headers.Add("Idempotency-Key", key);
        var respRetry = await client.SendAsync(reqRetry);
        respRetry.StatusCode.Should().Be(HttpStatusCode.OK);

        // Second attempt on the exact same 5 questions also awards 0
        var (start2, q2, correct2, wrong2) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp2 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start2.AttemptId}/submit",
            BuildAnswers(q2, correctCount: 5, wrongCount: 0, correct2, wrong2),
            TestJson.Options);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync()))
        {
            doc2.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(0);
        }

        var profile = await db.StudentProfiles.AsNoTracking().SingleAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(25);
    }

    [Fact]
    public async Task ConcurrentSubmit_OneAward()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var body = BuildAnswers(q1, correctCount: 5, wrongCount: 0, correct1, wrong1);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            client.PostAsJsonAsync(
                $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit",
                body,
                TestJson.Options)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(5);

        await using var verifyDb = GetDbContext();
        var profile = await verifyDb.StudentProfiles.AsNoTracking().SingleAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(25);

        var ledgerCount = await verifyDb.PointsTransactions.AsNoTracking()
            .CountAsync(p => p.StudentId == studentId && p.Reason.StartsWith($"quizq:{quiz.Id}:"));
        ledgerCount.Should().Be(QuestionsPerAttempt);
    }

    [Fact]
    public async Task PointsAreFivePerCorrect()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit",
            BuildAnswers(q1, correctCount: 3, wrongCount: 2, correct1, wrong1),
            TestJson.Options);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("score").GetDecimal().Should().Be(15);
        doc.RootElement.GetProperty("maxScore").GetInt32().Should().Be(25);
        doc.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(15);

        var ledger = await db.PointsTransactions.AsNoTracking()
            .Where(p => p.StudentId == studentId && p.Reason.StartsWith($"quizq:{quiz.Id}:"))
            .ToListAsync();
        ledger.Should().HaveCount(3);
        ledger.Should().OnlyContain(t => t.Points == 5);
    }

    [Fact]
    public async Task WrongAndUnanswered_AwardNothing()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        // 0 correct, 3 wrong, 2 unanswered
        var resp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit",
            BuildAnswers(q1, correctCount: 0, wrongCount: 3, correct1, wrong1),
            TestJson.Options);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("score").GetDecimal().Should().Be(0);
        doc.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(0);
        doc.RootElement.GetProperty("weakTopics").GetArrayLength().Should().Be(1);

        var profile = await db.StudentProfiles.AsNoTracking().SingleAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(0);

        var ledgerCount = await db.PointsTransactions.AsNoTracking()
            .CountAsync(p => p.StudentId == studentId);
        ledgerCount.Should().Be(0);
    }

    [Fact]
    public async Task CountedScoreMatchesPolicy()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 10);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Attempt 1: 4 of 5 correct -> score 20, countedScore 20, +20 pts
        var (start1, q1, correct1, wrong1) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp1 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start1.AttemptId}/submit",
            BuildAnswers(q1, correctCount: 4, wrongCount: 1, correct1, wrong1),
            TestJson.Options);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);

        // Attempt 2: lower score 10 on new questions under Highest -> Attempt 1 remains counted,
        // so countedScore stays 20 and non-counted Attempt 2 awards 0 points.
        var (start2, q2, correct2, wrong2) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
        var resp2 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{start2.AttemptId}/submit",
            BuildAnswers(q2, correctCount: 2, wrongCount: 3, correct2, wrong2),
            TestJson.Options);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync());
        doc2.RootElement.GetProperty("score").GetDecimal().Should().Be(10);
        doc2.RootElement.GetProperty("countedScore").GetDecimal().Should().Be(20);
        doc2.RootElement.GetProperty("scorePolicy").GetString().Should().Be("Highest");
        doc2.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(0);
        doc2.RootElement.GetProperty("attemptsRemaining").GetInt32().Should().Be(1);

        var profile = await db.StudentProfiles.AsNoTracking().SingleAsync(sp => sp.StudentId == studentId);
        profile.TotalPoints.Should().Be(20);
    }

    [Fact]
    public async Task FourthAttempt_Returns409()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, quiz, _) = await SeedQuizAsync(db, scorePolicy: "Highest", questionCount: 5, maxAttempts: 3);
        var client = _factory.CreateAuthenticatedClient(studentId);

        for (var i = 1; i <= 3; i++)
        {
            var (started, q, correct, wrong) = await StartQuizWithOptionsAsync(db, client, quiz.Id);
            var submitResp = await client.PostAsJsonAsync(
                $"/api/v1/quizzes/{quiz.Id}/attempts/{started.AttemptId}/submit",
                BuildAnswers(q, correctCount: 1, wrongCount: 4, correct, wrong),
                TestJson.Options);
            submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var fourthStart = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        fourthStart.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await fourthStart.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.AttemptLimitReached);
    }
}

