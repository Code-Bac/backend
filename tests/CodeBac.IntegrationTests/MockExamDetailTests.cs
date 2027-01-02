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

namespace CodeBac.IntegrationTests;

public class MockExamDetailTests : IClassFixture<TestWebApplicationFactory>
{
    private const string SecretExplanation = "TOP_SECRET_MOCK_EXAM_EXPLANATION_C7";

    private readonly TestWebApplicationFactory _factory;

    public MockExamDetailTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NoAnswerKeys()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (exam, questions) = await SeedMockExamAsync(db, questionCount: 3);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/mock-exams/{exam.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var raw = await resp.Content.ReadAsStringAsync();
        raw.Should().NotContain(SecretExplanation);
        raw.Should().NotContain("isCorrect");
        raw.Should().NotContain("correctAnswer");
        raw.Should().NotContain("explanation");
        raw.Should().NotContain("\"questions\"", "pre-attempt detail must withhold exam questions until a timed attempt starts");

        var dto = await resp.Content.ReadFromJsonAsync<MockExamDetailDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.ExamId.Should().Be(exam.Id);
        dto.Title.Should().Be(exam.Title);
        dto.DurationMinutes.Should().Be(exam.DurationMinutes);
        dto.MaxAttempts.Should().Be(exam.MaxAttempts);
        dto.QuestionCount.Should().Be(3);

        // Questions are revealed only after starting an attempt and never include answer keys.
        var startResp = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        started.Should().NotBeNull();
        started!.QuestionCount.Should().Be(3);

        var attemptResp = await client.GetAsync($"/api/v1/mock-exams/{exam.Id}/attempts/{started.AttemptId}");
        attemptResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var attemptRaw = await attemptResp.Content.ReadAsStringAsync();
        attemptRaw.Should().NotContain(SecretExplanation);
        attemptRaw.Should().NotContain("isCorrect");
        attemptRaw.Should().NotContain("correctAnswer");
        attemptRaw.Should().NotContain("explanation");

        var attemptDto = JsonSerializer.Deserialize<MockExamAttemptDto>(attemptRaw, TestJson.Options);
        attemptDto.Should().NotBeNull();
        attemptDto!.Questions.Should().HaveCount(3);
        attemptDto.Questions.Should().OnlyContain(q => q.Options.Count == 2);
        attemptDto.Questions.Select(q => q.QuestionId).Should().ContainInOrder(questions.Select(q => q.Id));
    }

    [Fact]
    public async Task Missing_Returns404()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (deletedExam, _) = await SeedMockExamAsync(db, questionCount: 2, softDeletedExam: true);
        var (examInDeletedSubject, _) = await SeedMockExamAsync(db, questionCount: 2, softDeletedSubject: true);

        var client = _factory.CreateAuthenticatedClient(studentId);

        (await client.GetAsync($"/api/v1/mock-exams/{Guid.NewGuid()}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/mock-exams/{deletedExam.Id}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/mock-exams/{examInDeletedSubject.Id}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task QuestionOrder_IsStable()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var (exam, expectedQuestions) = await SeedMockExamAsync(db, questionCount: 4, includeDeletedQuestion: true);

        var client = _factory.CreateAuthenticatedClient(studentId);

        var detail = await (await client.GetAsync($"/api/v1/mock-exams/{exam.Id}"))
            .Content.ReadFromJsonAsync<MockExamDetailDto>(TestJson.Options);
        detail!.QuestionCount.Should().Be(4, "soft-deleted questions must be excluded");

        var startResp = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        started.Should().NotBeNull();
        started!.QuestionCount.Should().Be(4);

        var first = await (await client.GetAsync($"/api/v1/mock-exams/{exam.Id}/attempts/{started.AttemptId}"))
            .Content.ReadFromJsonAsync<MockExamAttemptDto>(TestJson.Options);
        var second = await (await client.GetAsync($"/api/v1/mock-exams/{exam.Id}/attempts/{started.AttemptId}"))
            .Content.ReadFromJsonAsync<MockExamAttemptDto>(TestJson.Options);

        first!.Questions.Select(q => q.QuestionId).Should().Equal(expectedQuestions.Select(q => q.Id));
        first.Questions.Select(q => q.Order).Should().Equal(1, 2, 3, 4);
        second!.Questions.Select(q => q.QuestionId).Should().Equal(first.Questions.Select(q => q.QuestionId));
    }

    [Fact]
    public async Task StartRouteAlias()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentA = await SeedStudentAsync(db);
        var studentB = await SeedStudentAsync(db);
        var (exam, _) = await SeedMockExamAsync(db, questionCount: 2);

        var clientA = _factory.CreateAuthenticatedClient(studentA);
        var clientB = _factory.CreateAuthenticatedClient(studentB);

        // Canonical spec route: POST /api/v1/mock-exams/{id}/attempts
        var idemKey = $"mock-alias-{Guid.NewGuid():N}";
        using var reqA1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/mock-exams/{exam.Id}/attempts");
        reqA1.Headers.Add("Idempotency-Key", idemKey);
        var respA1 = await clientA.SendAsync(reqA1);
        respA1.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedA = await respA1.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        startedA.Should().NotBeNull();

        // Same Idempotency-Key via /start replays the exact same attempt
        using var reqAReplay = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/mock-exams/{exam.Id}/start");
        reqAReplay.Headers.Add("Idempotency-Key", idemKey);
        var replayResp = await clientA.SendAsync(reqAReplay);
        replayResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayedA = await replayResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        replayedA!.AttemptId.Should().Be(startedA!.AttemptId);

        // Fresh call to /start while attempt from /attempts is active returns 409
        (await clientA.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Legacy route: POST /api/v1/mock-exams/{id}/start creates one attempt for studentB
        var respB = await clientB.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        respB.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedB = await respB.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        startedB.Should().NotBeNull();

        // Calling /attempts while /start attempt is active returns 409
        (await clientB.PostAsync($"/api/v1/mock-exams/{exam.Id}/attempts", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.MockExamAttempts.CountAsync(a => a.ExamId == exam.Id && a.StudentId == studentA)).Should().Be(1);
        (await verifyDb.MockExamAttempts.CountAsync(a => a.ExamId == exam.Id && a.StudentId == studentB)).Should().Be(1);
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c7_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C7 Student {id:N}",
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

    private static async Task<(MockExam Exam, List<Question> ActiveQuestions)> SeedMockExamAsync(
        CodeBacDbContext db,
        int questionCount,
        bool softDeletedExam = false,
        bool softDeletedSubject = false,
        bool includeDeletedQuestion = false)
    {
        var subject = new Subject
        {
            TitleAr = "مادة C7",
            TitleEn = $"C7 Subject {Guid.NewGuid():N}",
            IsDeleted = softDeletedSubject,
            DeletedAt = softDeletedSubject ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = "وحدة C7",
            TitleEn = "C7 Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = "درس C7",
            TitleEn = "C7 Lesson",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var exam = new MockExam
        {
            SubjectId = subject.Id,
            Title = $"C7 Mock Exam {Guid.NewGuid():N}",
            DurationMinutes = 30,
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            IsDeleted = softDeletedExam,
            DeletedAt = softDeletedExam ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.MockExams.Add(exam);

        var activeQuestions = new List<Question>();
        // Insert in reverse order to prove OrderIndex controls stable ordering
        for (var order = questionCount; order >= 1; order--)
        {
            var q = new Question
            {
                LessonId = lesson.Id,
                QuestionText = $"Exam Question #{order}",
                QuestionType = "MultipleChoice",
                Difficulty = "Medium",
                Explanation = SecretExplanation,
                CreatedAt = DateTime.UtcNow
            };
            q.Options.Add(new AnswerOption { OptionText = $"Correct {order}", IsCorrect = true, CreatedAt = DateTime.UtcNow });
            q.Options.Add(new AnswerOption { OptionText = $"Wrong {order}", IsCorrect = false, CreatedAt = DateTime.UtcNow });
            db.Questions.Add(q);
            db.MockExamQuestions.Add(new MockExamQuestion
            {
                ExamId = exam.Id,
                QuestionId = q.Id,
                OrderIndex = order
            });
            activeQuestions.Add(q);
        }

        activeQuestions.Reverse();

        if (includeDeletedQuestion)
        {
            var deletedQ = new Question
            {
                LessonId = lesson.Id,
                QuestionText = "Deleted Exam Question",
                QuestionType = "MultipleChoice",
                Difficulty = "Easy",
                Explanation = SecretExplanation,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };
            deletedQ.Options.Add(new AnswerOption { OptionText = "A", IsCorrect = true, CreatedAt = DateTime.UtcNow });
            db.Questions.Add(deletedQ);
            db.MockExamQuestions.Add(new MockExamQuestion
            {
                ExamId = exam.Id,
                QuestionId = deletedQ.Id,
                OrderIndex = questionCount + 1
            });
        }

        await db.SaveChangesAsync();
        return (exam, activeQuestions);
    }
}

