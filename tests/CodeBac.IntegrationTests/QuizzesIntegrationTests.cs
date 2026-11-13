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

    // ── Submit / grading (Sprint 4.2) ──────────────────────────────────

    private static async Task<Dictionary<Guid, Guid>> GetCorrectOptionsAsync(
        CodeBacDbContext db, IEnumerable<Guid> questionIds)
    {
        var ids = questionIds.ToList();
        return await db.AnswerOptions
            .Where(o => ids.Contains(o.QuestionId) && o.IsCorrect)
            .ToDictionaryAsync(o => o.QuestionId, o => o.Id);
    }

    private static QuizSubmitRequest BuildSubmitBody(IEnumerable<(Guid QuestionId, Guid? SelectedOptionId)> answers) =>
        new(answers.Select(a => new QuizSubmittedAnswerDto(a.QuestionId, a.SelectedOptionId)).ToList());

    [Fact]
    public async Task SubmitQuiz_WhenAllCorrect_GradesFullScore_AwardsPointsOnce_AndRejectsResubmission()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db); // adaptive: 3 Easy + 2 Medium → max 19
        var client = _factory.CreateAuthenticatedClient(studentId);

        var start = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        start.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await start.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var allocated = await db.QuizAnswers
            .Where(a => a.AttemptId == started!.AttemptId)
            .Select(a => a.QuestionId)
            .ToListAsync();
        var correctOptions = await GetCorrectOptionsAsync(db, allocated);

        var submit = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started!.AttemptId}/submit",
            BuildSubmitBody(allocated.Select(q => (q, (Guid?)correctOptions[q]))),
            TestJson.Options);
        submit.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await submit.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        result.Should().NotBeNull();
        result!.Status.Should().Be("Submitted");
        result.Score.Should().Be(started.MaxScore);
        result.MaxScore.Should().Be(19);
        result.CorrectCount.Should().Be(QuestionsPerAttempt);
        result.PointsAwarded.Should().Be(19);
        result.Feedback.Should().HaveCount(QuestionsPerAttempt);
        result.Feedback.Should().OnlyContain(f => f.IsCorrect && f.CorrectOptionId != null);

        var attempt = await db.QuizAttempts.SingleAsync(a => a.Id == started.AttemptId);
        attempt.Status.Should().Be(QuizAttemptStatus.Submitted);
        attempt.SubmittedAt.Should().NotBeNull();
        attempt.Score.Should().Be(19);

        var answers = await db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == started.AttemptId)
            .ToListAsync();
        answers.Should().OnlyContain(a => a.IsCorrect && a.SelectedOptionId == correctOptions[a.QuestionId]);

        var ledger = await db.PointsTransactions
            .Where(p => p.StudentId == studentId && p.Reason.StartsWith($"quizq:{quiz.Id}:"))
            .ToListAsync();
        ledger.Should().HaveCount(QuestionsPerAttempt);
        ledger.Sum(p => p.Points).Should().Be(19);

        var profile = await db.StudentProfiles
            .AsNoTracking()
            .SingleAsync(p => p.StudentId == studentId);
        profile.TotalPoints.Should().Be(19);

        var resubmit = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started.AttemptId}/submit",
            BuildSubmitBody(allocated.Select(q => (q, (Guid?)correctOptions[q]))),
            TestJson.Options);
        resubmit.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = await ReadProblemAsync(resubmit);
        problem.RootElement.GetProperty("title").GetString().Should().Be("ATTEMPT_ALREADY_SUBMITTED");
    }

    [Fact]
    public async Task SubmitQuiz_WhenSameQuestionsRetriedInSecondAttempt_DoesNotReawardPoints()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        // Small bank → curated (non-adaptive) path; attempt 2 repeats the same 5 questions.
        var (_, quiz, _) = await CreateQuizAsync(db, easy: 2, medium: 2, hard: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var first = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        var firstAttempt = await first.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        var firstQuestions = await db.QuizAnswers
            .Where(a => a.AttemptId == firstAttempt!.AttemptId)
            .Select(a => a.QuestionId)
            .ToListAsync();

        var correctOptions = await GetCorrectOptionsAsync(db, firstQuestions);

        var firstSubmit = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{firstAttempt!.AttemptId}/submit",
            BuildSubmitBody(firstQuestions.Select(q => (q, (Guid?)correctOptions[q]))),
            TestJson.Options);
        firstSubmit.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = await firstSubmit.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        firstResult!.PointsAwarded.Should().Be(24); // 2*3 + 2*5 + 1*8

        var second = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondAttempt = await second.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var secondQuestions = await db.QuizAnswers
            .Where(a => a.AttemptId == secondAttempt!.AttemptId)
            .Select(a => a.QuestionId)
            .ToListAsync();
        secondQuestions.Should().BeEquivalentTo(firstQuestions, "the curated bank is exhausted after one attempt");

        var secondSubmit = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{secondAttempt!.AttemptId}/submit",
            BuildSubmitBody(secondQuestions.Select(q => (q, (Guid?)correctOptions[q]))),
            TestJson.Options);
        secondSubmit.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondResult = await secondSubmit.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);

        secondResult!.Score.Should().Be(24);
        secondResult!.PointsAwarded.Should().Be(0, "points are awarded once per (student, question)");

        var profile = await db.StudentProfiles
            .AsNoTracking()
            .SingleAsync(p => p.StudentId == studentId);
        profile.TotalPoints.Should().Be(24);

        var ledger = await db.PointsTransactions
            .Where(p => p.StudentId == studentId && p.Reason.StartsWith($"quizq:{quiz.Id}:"))
            .ToListAsync();
        ledger.Should().HaveCount(firstQuestions.Count);
    }

    [Fact]
    public async Task SubmitQuiz_WhenUnanswered_GradesAsIncorrect_ButStillCountsPointsForCorrectOnes()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var start = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        var started = await start.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var allocated = await db.QuizAnswers
            .Where(a => a.AttemptId == started!.AttemptId)
            .ToListAsync();
        var correctOptions = await GetCorrectOptionsAsync(db, allocated.Select(a => a.QuestionId));

        // Answer only the first allocated question correctly.
        var target = allocated[0];
        var targetPoints = db.Questions.Where(q => q.Id == target.QuestionId)
            .Select(q => q.Difficulty).Single() == "Easy" ? 3 : 5;

        var submit = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started!.AttemptId}/submit",
            BuildSubmitBody([(target.QuestionId, (Guid?)correctOptions[target.QuestionId])]),
            TestJson.Options);
        submit.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await submit.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        result!.CorrectCount.Should().Be(1);
        result.Score.Should().Be(targetPoints);
        result.Feedback.Should().HaveCount(allocated.Count);
        result.Feedback.Count(f => f.SelectedOptionId == null && !f.IsCorrect)
            .Should().Be(allocated.Count - 1, "unanswered questions are graded as incorrect");

        var answers = await db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == started.AttemptId)
            .ToListAsync();
        answers.Single(a => a.QuestionId == target.QuestionId).IsCorrect.Should().BeTrue();
        answers.Where(a => a.QuestionId != target.QuestionId)
            .Should().OnlyContain(a => !a.IsCorrect && a.SelectedOptionId == null);
    }

    [Fact]
    public async Task SubmitQuiz_WhenExpired_Returns409_AndConsumesSlot()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var stale = new QuizAttempt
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
        db.QuizAttempts.Add(stale);
        await db.SaveChangesAsync();

        var response = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{stale.Id}/submit",
            BuildSubmitBody([]),
            TestJson.Options);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var problem = await ReadProblemAsync(response);
        problem.RootElement.GetProperty("title").GetString().Should().Be("ATTEMPT_EXPIRED");

        await db.Entry(stale).ReloadAsync();
        stale.Status.Should().Be(QuizAttemptStatus.Expired);
        stale.SubmittedAt.Should().NotBeNull();
        stale.Score.Should().Be(0);
    }

    [Fact]
    public async Task SubmitQuiz_WhenForeignAttempt_Returns404_NotEnumerable()
    {
        await using var db = GetDbContext();
        var owner = await CreateStudentAsync(db, Guid.NewGuid());
        var attacker = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var ownerClient = _factory.CreateAuthenticatedClient(owner);
        var attackerClient = _factory.CreateAuthenticatedClient(attacker);

        var start = await ownerClient.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        var started = await start.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var response = await attackerClient.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started!.AttemptId}/submit",
            BuildSubmitBody([]),
            TestJson.Options);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SubmitQuiz_WithInvalidPayload_Returns400_WithErrorCode()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, quiz, _) = await CreateQuizAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var start = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/start", null);
        var started = await start.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var allocated = await db.QuizAnswers
            .Where(a => a.AttemptId == started!.AttemptId)
            .Select(a => a.QuestionId)
            .ToListAsync();
        var correctOptions = await GetCorrectOptionsAsync(db, allocated);

        // Duplicate answer for the same question.
        var duplicate = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started!.AttemptId}/submit",
            BuildSubmitBody([(allocated[0], (Guid?)correctOptions[allocated[0]]), (allocated[0], (Guid?)correctOptions[allocated[0]])]),
            TestJson.Options);
        duplicate.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var problem = await ReadProblemAsync(duplicate))
            problem.RootElement.GetProperty("title").GetString().Should().Be("DUPLICATE_ANSWER");

        // Question that is not part of the attempt.
        var foreignQuestionId = (await db.Questions
            .Where(q => q.LessonId == quiz.LessonId && !allocated.Contains(q.Id))
            .Select(q => q.Id)
            .FirstAsync());
        var notInAttempt = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started.AttemptId}/submit",
            BuildSubmitBody([(foreignQuestionId, (Guid?)null)]),
            TestJson.Options);
        notInAttempt.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var problem = await ReadProblemAsync(notInAttempt))
            problem.RootElement.GetProperty("title").GetString().Should().Be("QUESTION_NOT_IN_ATTEMPT");

        // Option that belongs to a different question.
        var wrongOption = await db.AnswerOptions
            .Where(o => o.QuestionId == allocated[1])
            .Select(o => o.Id)
            .FirstAsync();
        var invalidOption = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{started.AttemptId}/submit",
            BuildSubmitBody([(allocated[0], (Guid?)wrongOption)]),
            TestJson.Options);
        invalidOption.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var problem = await ReadProblemAsync(invalidOption))
            problem.RootElement.GetProperty("title").GetString().Should().Be("INVALID_OPTION");
    }
}
