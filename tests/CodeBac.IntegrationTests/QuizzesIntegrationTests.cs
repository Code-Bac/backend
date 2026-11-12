using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

public class QuizzesIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private const int QuestionsPerAttempt = 5;

    private readonly TestWebApplicationFactory _factory;

    public QuizzesIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private static async Task<Guid> CreateStudentAsync(CodeBacDbContext db, Guid studentId)
    {
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"quiz_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Quiz Student {studentId:N}",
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

    private static async Task<(Lesson Lesson, Quiz Quiz, List<Question> Questions)> CreateQuizAsync(
        CodeBacDbContext db,
        int easy = 5,
        int medium = 5,
        int hard = 5,
        int maxAttempts = 3)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Quiz Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        var questions = new List<Question>();

        void AddQuestions(string difficulty, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var question = new Question
                {
                    Id = Guid.NewGuid(),
                    LessonId = lesson.Id,
                    QuestionText = $"{difficulty} question {i}",
                    QuestionType = "MultipleChoice",
                    Difficulty = difficulty,
                    CreatedAt = DateTime.UtcNow
                };

                for (var option = 0; option < 4; option++)
                {
                    question.Options.Add(new AnswerOption
                    {
                        Id = Guid.NewGuid(),
                        QuestionId = question.Id,
                        OptionText = $"Option {option}",
                        IsCorrect = option == 0,
                        CreatedAt = DateTime.UtcNow
                    });
                }

                questions.Add(question);
                db.Questions.Add(question);
            }
        }

        AddQuestions("Easy", easy);
        AddQuestions("Medium", medium);
        AddQuestions("Hard", hard);

        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Lesson Quiz",
            MaxAttempts = maxAttempts,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };

        db.Quizzes.Add(quiz);

        // Curated fallback set (used when the adaptive bank threshold is not met).
        var curated = questions.Take(QuestionsPerAttempt).ToList();
        for (var i = 0; i < curated.Count; i++)
        {
            db.QuizQuestions.Add(new QuizQuestion
            {
                QuizId = quiz.Id,
                QuestionId = curated[i].Id,
                OrderIndex = i
            });
        }

        await db.SaveChangesAsync();

        return (lesson, quiz, questions);
    }

    private static async Task<JsonDocument> ReadProblemAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(body);
    }

    [Fact]
    public async Task GetQuiz_ReturnsMetadata_And404ForUnknown()
    {
        await using var db = GetDbContext();
        var (_, quiz, _) = await CreateQuizAsync(db, easy: 2, medium: 2, hard: 2);
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());

        var response = await client.GetAsync($"/api/v1/quizzes/{quiz.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await response.Content.ReadFromJsonAsync<QuizDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.Id.Should().Be(quiz.Id);
        dto.MaxAttempts.Should().Be(3);

        var missing = await client.GetAsync($"/api/v1/quizzes/{Guid.NewGuid()}");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task StartQuiz_AllocatesFivePlaceholders_LocksMasteryTier_AndComputesMaxScore()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var response = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        result.Should().NotBeNull();
        result!.AttemptNumber.Should().Be(1);
        result.MasteryTier.Should().Be("Foundational");
        result.DurationMinutes.Should().Be(15);
        result.QuestionsAllocated.Should().Be(QuestionsPerAttempt);

        // Foundational mix: 3 Easy (3 pts) + 2 Medium (5 pts) = 19
        result.MaxScore.Should().Be(19);

        var placeholders = await db.QuizAnswers
            .Where(a => a.AttemptId == result.AttemptId)
            .ToListAsync();

        placeholders.Should().HaveCount(QuestionsPerAttempt);
        placeholders.Should().OnlyContain(a => a.SelectedOptionId == null && !a.IsCorrect);
        placeholders.Select(a => a.QuestionId).Should().OnlyHaveUniqueItems();

        var attempt = await db.QuizAttempts.SingleAsync(a => a.Id == result.AttemptId);
        attempt.Status.Should().Be(QuizAttemptStatus.InProgress);
        attempt.AttemptNumber.Should().Be(1);
        attempt.MaxScore.Should().Be(result.MaxScore);
        attempt.MasteryTier.Should().Be("Foundational");

        var logged = await db.AiInteractions
            .Where(i => i.StudentId == studentId && i.Prompt == "QUIZ_MASTERY_EVALUATION")
            .ToListAsync();
        logged.Should().HaveCount(1);
    }

    [Fact]
    public async Task StartQuiz_WhenActiveAttemptExists_Returns409WithAttemptId()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var first = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = await first.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var second = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var problem = await ReadProblemAsync(second);
        problem.RootElement.GetProperty("title").GetString().Should().Be("ACTIVE_ATTEMPT_EXISTS");
        problem.RootElement.GetProperty("attemptId").GetGuid().Should().Be(firstResult!.AttemptId);
    }

    [Fact]
    public async Task StartQuiz_WhenActiveAttemptExpired_CommitsExpiryBefore409_AndConsumesSlot()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var staleAttempt = new QuizAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            QuizId = quiz.Id,
            Status = QuizAttemptStatus.InProgress,
            AttemptNumber = 1,
            MaxScore = 19,
            MasteryTier = "Foundational",
            StartedAt = DateTime.UtcNow.AddMinutes(-30),
            CreatedAt = DateTime.UtcNow.AddMinutes(-30)
        };

        db.QuizAttempts.Add(staleAttempt);
        await db.SaveChangesAsync();

        var response = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var problem = await ReadProblemAsync(response);
        problem.RootElement.GetProperty("title").GetString().Should().Be("ATTEMPT_EXPIRED");

        await db.Entry(staleAttempt).ReloadAsync();
        staleAttempt.Status.Should().Be(QuizAttemptStatus.Expired);
        staleAttempt.SubmittedAt.Should().NotBeNull();
        staleAttempt.Score.Should().Be(0);

        // The expired attempt consumed the slot; the next start is attempt 2.
        var retry = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        retry.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await retry.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        result!.AttemptNumber.Should().Be(2);
    }

    [Fact]
    public async Task StartQuiz_ReusesLockedMasteryTier_OnLaterAttempts()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        db.QuizAttempts.Add(new QuizAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            QuizId = quiz.Id,
            Status = QuizAttemptStatus.Submitted,
            AttemptNumber = 1,
            Score = 5,
            MaxScore = 19,
            MasteryTier = "Advanced",
            StartedAt = DateTime.UtcNow.AddMinutes(-20),
            SubmittedAt = DateTime.UtcNow.AddMinutes(-10),
            CreatedAt = DateTime.UtcNow.AddMinutes(-20)
        });

        await db.SaveChangesAsync();

        var response = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        result!.AttemptNumber.Should().Be(2);
        result.MasteryTier.Should().Be("Advanced", "the tier locked on Attempt 1 must not be re-derived");

        // Advanced mix: 1 Easy (3) + 2 Medium (5) + 2 Hard (8) = 29
        result.MaxScore.Should().Be(29);
    }

    [Fact]
    public async Task StartQuiz_AfterThreeConsumedAttempts_Returns409AttemptLimitReached()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db, maxAttempts: 3);
        var client = _factory.CreateAuthenticatedClient(studentId);

        for (var attemptNumber = 1; attemptNumber <= 3; attemptNumber++)
        {
            db.QuizAttempts.Add(new QuizAttempt
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                QuizId = quiz.Id,
                Status = QuizAttemptStatus.Submitted,
                AttemptNumber = attemptNumber,
                Score = 10,
                MaxScore = 19,
                MasteryTier = "Foundational",
                StartedAt = DateTime.UtcNow.AddMinutes(-attemptNumber * 20),
                SubmittedAt = DateTime.UtcNow.AddMinutes(-attemptNumber * 10),
                CreatedAt = DateTime.UtcNow.AddMinutes(-attemptNumber * 20)
            });
        }

        await db.SaveChangesAsync();

        var response = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var problem = await ReadProblemAsync(response);
        problem.RootElement.GetProperty("title").GetString().Should().Be("ATTEMPT_LIMIT_REACHED");
    }

    [Fact]
    public async Task StartQuiz_SecondAttempt_DoesNotRepeatAssignedQuestions()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db, easy: 6, medium: 6, hard: 5);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var first = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = await first.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var firstAttempt = await db.QuizAttempts.SingleAsync(a => a.Id == firstResult!.AttemptId);
        firstAttempt.Status = QuizAttemptStatus.Submitted;
        firstAttempt.SubmittedAt = DateTime.UtcNow;
        firstAttempt.Score = 10;
        await db.SaveChangesAsync();

        var firstQuestions = await db.QuizAnswers
            .Where(a => a.AttemptId == firstResult!.AttemptId)
            .Select(a => a.QuestionId)
            .ToListAsync();

        var second = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondResult = await second.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var secondQuestions = await db.QuizAnswers
            .Where(a => a.AttemptId == secondResult!.AttemptId)
            .Select(a => a.QuestionId)
            .ToListAsync();

        secondQuestions.Should().HaveCount(QuestionsPerAttempt);
        secondQuestions.Should().NotIntersectWith(firstQuestions);
    }

    [Fact]
    public async Task GetAttempt_ReturnsQuestionsWithoutCorrectness_AndHidesOtherStudentsAttempts()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var start = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        var started = await start.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var raw = await client.GetStringAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{started!.AttemptId}");
        raw.Should().NotContain("isCorrect", "correctness flags must never reach the client");
        raw.Should().NotContain("explanation");

        var attempt = JsonSerializer.Deserialize<QuizAttemptDto>(raw, TestJson.Options);
        attempt.Should().NotBeNull();
        attempt!.AttemptId.Should().Be(started.AttemptId);
        attempt.Status.Should().Be("InProgress");
        attempt.Questions.Should().HaveCount(QuestionsPerAttempt);
        attempt.Questions.Should().OnlyContain(q => q.Options.Count == 4);
        attempt.RemainingSeconds.Should().BeGreaterThan(0);

        var otherStudentId = await CreateStudentAsync(db, Guid.NewGuid());
        var otherClient = _factory.CreateAuthenticatedClient(otherStudentId);

        var forbidden = await otherClient.GetAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{started.AttemptId}");
        forbidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
