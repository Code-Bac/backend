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

public class QuizAnswerSaveTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public QuizAnswerSaveTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OwnAttempt_Saves()
    {
        var (studentId, quiz, attemptId, questions) = await StartAttemptAsync();
        var client = _factory.CreateAuthenticatedClient(studentId);

        var q0 = questions[0];
        var q1 = questions[1];
        var opt0 = q0.Options[0].Id;
        var opt1 = q1.Options[1].Id;

        var saveResp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([
                new QuizSubmittedAnswerDto(q0.QuestionId, opt0),
                new QuizSubmittedAnswerDto(q1.QuestionId, opt1)
            ]));

        saveResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var saved = await saveResp.Content.ReadFromJsonAsync<SaveAnswersResponseDto>(TestJson.Options);
        saved.Should().NotBeNull();
        saved!.AttemptId.Should().Be(attemptId);
        saved.SavedCount.Should().Be(2);
        saved.AnsweredCount.Should().Be(2);
        saved.TotalQuestions.Should().Be(questions.Count);

        // Resuming the attempt returns the saved answers and leaves untouched questions null
        var resumeResp = await client.GetAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}");
        resumeResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var resumed = await resumeResp.Content.ReadFromJsonAsync<QuizAttemptDto>(TestJson.Options);
        resumed!.Questions.Single(q => q.QuestionId == q0.QuestionId).SelectedOptionId.Should().Be(opt0);
        resumed.Questions.Single(q => q.QuestionId == q1.QuestionId).SelectedOptionId.Should().Be(opt1);
        resumed.Questions.Single(q => q.QuestionId == questions[2].QuestionId).SelectedOptionId.Should().BeNull();

        // Clearing a saved selection with null preserves other saved answers
        var clearResp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(q1.QuestionId, null)]));
        clearResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var cleared = await clearResp.Content.ReadFromJsonAsync<SaveAnswersResponseDto>(TestJson.Options);
        cleared!.AnsweredCount.Should().Be(1);

        // Invalid option from another question is rejected with 400 INVALID_OPTION
        var badOptResp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(q0.QuestionId, opt1)]));
        badOptResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await badOptResp.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.InvalidOption);

        // Duplicate question is rejected with 400 DUPLICATE_ANSWER
        var dupResp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([
                new QuizSubmittedAnswerDto(q0.QuestionId, opt0),
                new QuizSubmittedAnswerDto(q0.QuestionId, opt0)
            ]));
        dupResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await dupResp.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.DuplicateAnswer);

        // Question not in attempt is rejected with 400 QUESTION_NOT_IN_ATTEMPT
        var unknownQResp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(Guid.NewGuid(), null)]));
        unknownQResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await unknownQResp.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.QuestionNotInAttempt);

        // Submitting locks the attempt; saving afterwards returns 409 ATTEMPT_ALREADY_SUBMITTED
        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/submit",
            new QuizSubmitRequest(questions.Select(q => new QuizSubmittedAnswerDto(q.QuestionId, q.Options[0].Id)).ToList()));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var afterSubmitResp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(q0.QuestionId, opt0)]));
        afterSubmitResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await afterSubmitResp.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.AttemptAlreadySubmitted);
    }

    [Fact]
    public async Task OtherStudent_Returns404()
    {
        var (_, quiz, attemptId, questions) = await StartAttemptAsync();

        Guid otherStudentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            otherStudentId = await SeedStudentAsync(db);
        }

        var otherClient = _factory.CreateAuthenticatedClient(otherStudentId);

        // Another student cannot save answers to someone else's attempt
        var otherResp = await otherClient.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(questions[0].QuestionId, questions[0].Options[0].Id)]));
        otherResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Unknown attempt returns 404
        var unknownResp = await otherClient.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{Guid.NewGuid()}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(questions[0].QuestionId, questions[0].Options[0].Id)]));
        unknownResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Expired_Returns409()
    {
        var (studentId, quiz, attemptId, questions) = await StartAttemptAsync();

        // Backdate StartedAt well past duration + grace so the attempt is expired
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var attempt = await db.QuizAttempts.SingleAsync(a => a.Id == attemptId);
            attempt.StartedAt = DateTime.UtcNow.AddHours(-2);
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.PutAsJsonAsync(
            $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers",
            new SaveAnswersRequest([new QuizSubmittedAnswerDto(questions[0].QuestionId, questions[0].Options[0].Id)]));

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.AttemptExpired);

        // Durable expiry persisted
        using (var verifyScope = _factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var attempt = await db.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
            attempt.Status.Should().Be(QuizAttemptStatus.Expired);
            attempt.SubmittedAt.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task RepeatedSave_IsIdempotent()
    {
        var (studentId, quiz, attemptId, questions) = await StartAttemptAsync();
        var client = _factory.CreateAuthenticatedClient(studentId);

        var q0 = questions[0];
        var wrongOpt = q0.Options.Single(o => o.Text == "Wrong").Id;
        var correctOpt = q0.Options.Single(o => o.Text == "Correct").Id;

        var payload1 = new SaveAnswersRequest([new QuizSubmittedAnswerDto(q0.QuestionId, wrongOpt)]);

        // Same payload twice -> identical persisted state, no duplicate rows
        var r1 = await client.PutAsJsonAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers", payload1);
        r1.StatusCode.Should().Be(HttpStatusCode.OK);
        var r2 = await client.PutAsJsonAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers", payload1);
        r2.StatusCode.Should().Be(HttpStatusCode.OK);

        // Updating to the CORRECT option with an Idempotency-Key overwrites cleanly and replays identically
        var payload2 = new SaveAnswersRequest([new QuizSubmittedAnswerDto(q0.QuestionId, correctOpt)]);
        var idemKey = $"save-ans-{Guid.NewGuid():N}";

        using var req3 = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers")
        {
            Content = JsonContent.Create(payload2)
        };
        req3.Headers.Add("Idempotency-Key", idemKey);
        var r3 = await client.SendAsync(req3);
        r3.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto3 = await r3.Content.ReadFromJsonAsync<SaveAnswersResponseDto>(TestJson.Options);

        using var reqReplay = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers")
        {
            Content = JsonContent.Create(payload2)
        };
        reqReplay.Headers.Add("Idempotency-Key", idemKey);
        var rReplay = await client.SendAsync(reqReplay);
        rReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        var dtoReplay = await rReplay.Content.ReadFromJsonAsync<SaveAnswersResponseDto>(TestJson.Options);
        dtoReplay!.SavedAt.Should().Be(dto3!.SavedAt);

        // Reusing the same Idempotency-Key with a different payload returns 409 IDEMPOTENCY_KEY_REUSED
        using var reqConflict = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/quizzes/{quiz.Id}/attempts/{attemptId}/answers")
        {
            Content = JsonContent.Create(payload1)
        };
        reqConflict.Headers.Add("Idempotency-Key", idemKey);
        var rConflict = await client.SendAsync(reqConflict);
        rConflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await rConflict.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.IdempotencyKeyReused);

        // Reusing the same Idempotency-Key on a different quizId does not replay across scopes (returns 404)
        using var reqWrongQuiz = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/quizzes/{Guid.NewGuid()}/attempts/{attemptId}/answers")
        {
            Content = JsonContent.Create(payload2)
        };
        reqWrongQuiz.Headers.Add("Idempotency-Key", idemKey);
        (await client.SendAsync(reqWrongQuiz)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var rows = await db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == attemptId && a.QuestionId == q0.QuestionId)
            .ToListAsync();
        rows.Should().HaveCount(1);
        rows[0].SelectedOptionId.Should().Be(correctOpt);
        rows[0].IsCorrect.Should().BeFalse("saving the correct option must not prematurely grade the attempt");
    }

    private async Task<(Guid StudentId, Quiz Quiz, Guid AttemptId, IReadOnlyList<QuizQuestionDto> Questions)>
        StartAttemptAsync()
    {
        Guid studentId;
        Quiz quiz;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            quiz = await SeedQuizWithQuestionsAsync(db, questionCount: 3);
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var startResp = await client.PostAsync($"/api/v1/quizzes/{quiz.Id}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var attemptResp = await client.GetAsync($"/api/v1/quizzes/{quiz.Id}/attempts/{started!.AttemptId}");
        attemptResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var attemptDto = await attemptResp.Content.ReadFromJsonAsync<QuizAttemptDto>(TestJson.Options);

        return (studentId, quiz, started.AttemptId, attemptDto!.Questions);
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c6_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C6 Student {id:N}",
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

    private static async Task<Quiz> SeedQuizWithQuestionsAsync(CodeBacDbContext db, int questionCount)
    {
        var subject = new Subject { TitleAr = "مادة C6", TitleEn = $"C6 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { SubjectId = subject.Id, TitleAr = "وحدة C6", TitleEn = "C6 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { UnitId = unit.Id, TitleAr = "درس C6", TitleEn = "C6 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var quiz = new Quiz { LessonId = lesson.Id, Title = "C6 Quiz", MaxAttempts = 3, ScorePolicy = "Highest", CreatedAt = DateTime.UtcNow };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Quizzes.Add(quiz);

        for (var i = 0; i < questionCount; i++)
        {
            var q = new Question
            {
                LessonId = lesson.Id,
                QuestionText = $"C6 Question {i + 1}",
                QuestionType = "MultipleChoice",
                Difficulty = "Easy",
                CreatedAt = DateTime.UtcNow
            };
            q.Options.Add(new AnswerOption { OptionText = "Correct", IsCorrect = true, CreatedAt = DateTime.UtcNow });
            q.Options.Add(new AnswerOption { OptionText = "Wrong", IsCorrect = false, CreatedAt = DateTime.UtcNow });
            db.Questions.Add(q);
            db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = q.Id, OrderIndex = i + 1 });
        }

        await db.SaveChangesAsync();
        return quiz;
    }
}

