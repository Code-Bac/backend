using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class TextbookReferenceTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public TextbookReferenceTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RoundTrip()
    {
        var fixture = await SeedFixtureAsync(
            lessonTextbookReference: "Unit 3, pp. 55-62",
            lessonEstimatedDuration: 35,
            exerciseDifficulty: "Hard",
            questionDifficulty: " hard ",
            questionTextbookReference: "Unit 3, Q12");

        using var client = _factory.CreateAuthenticatedClient(fixture.StudentId, "student");

        // 1. Lesson summary via GET /api/v1/subjects/{id}/units
        var unitsResp = await client.GetAsync($"/api/v1/subjects/{fixture.SubjectId}/units");
        unitsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var units = await unitsResp.Content.ReadFromJsonAsync<List<UnitDto>>(TestJson.Options);
        var lessonSummary = units!.Single().Lessons.Single(l => l.Id == fixture.LessonId);
        lessonSummary.TextbookReference.Should().Be("Unit 3, pp. 55-62");
        lessonSummary.EstimatedDuration.Should().Be(35);

        // 2. Lesson detail via GET /api/v1/lessons/{id}
        var lessonResp = await client.GetAsync($"/api/v1/lessons/{fixture.LessonId}");
        lessonResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var lessonDetail = await lessonResp.Content.ReadFromJsonAsync<LessonDetailDto>(TestJson.Options);
        lessonDetail!.TextbookReference.Should().Be("Unit 3, pp. 55-62");
        lessonDetail.EstimatedDuration.Should().Be(35);

        // 3. Exercise detail via GET /api/v1/exercises/{id}
        var exerciseResp = await client.GetAsync($"/api/v1/exercises/{fixture.ExerciseId}");
        exerciseResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var exerciseDetail = await exerciseResp.Content.ReadFromJsonAsync<ExerciseDetailDto>(TestJson.Options);
        exerciseDetail!.Difficulty.Should().Be("Hard");

        // 4. Quiz question via start + GET /api/v1/quizzes/{id}/attempts/{attemptId}
        var startQuizResp = await client.PostAsync($"/api/v1/quizzes/{fixture.QuizId}/attempts", null);
        startQuizResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedQuiz = await startQuizResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var quizAttemptResp = await client.GetAsync($"/api/v1/quizzes/{fixture.QuizId}/attempts/{startedQuiz!.AttemptId}");
        quizAttemptResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var quizAttempt = await quizAttemptResp.Content.ReadFromJsonAsync<QuizAttemptDto>(TestJson.Options);
        var quizQuestion = quizAttempt!.Questions.Single(q => q.QuestionId == fixture.QuestionId);
        quizQuestion.Difficulty.Should().Be("Hard");
        quizQuestion.TextbookReference.Should().Be("Unit 3, Q12");

        // 5. Quiz submission feedback via POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit
        var submitQuizResp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{fixture.QuizId}/attempts/{startedQuiz.AttemptId}/submit",
            new QuizSubmitRequest([new QuizSubmittedAnswerDto(fixture.QuestionId, fixture.CorrectOptionId)]));
        submitQuizResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var quizSubmit = await submitQuizResp.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        quizSubmit!.Feedback.Single(f => f.QuestionId == fixture.QuestionId)
            .TextbookReference.Should().Be("Unit 3, Q12");

        // 6. Mock exam detail via GET /api/v1/mock-exams/{id}
        var examResp = await client.GetAsync($"/api/v1/mock-exams/{fixture.MockExamId}");
        examResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var examDetail = await examResp.Content.ReadFromJsonAsync<MockExamDetailDto>(TestJson.Options);
        var examQuestion = examDetail!.Questions.Single(q => q.QuestionId == fixture.QuestionId);
        examQuestion.Difficulty.Should().Be("Hard");
        examQuestion.TextbookReference.Should().Be("Unit 3, Q12");

        // 7. Mock exam attempt via start + GET /api/v1/mock-exams/{id}/attempts/{attemptId}
        var startExamResp = await client.PostAsync($"/api/v1/mock-exams/{fixture.MockExamId}/attempts", null);
        startExamResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedExam = await startExamResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        var examAttemptResp = await client.GetAsync($"/api/v1/mock-exams/{fixture.MockExamId}/attempts/{startedExam!.AttemptId}");
        examAttemptResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var examAttempt = await examAttemptResp.Content.ReadFromJsonAsync<MockExamAttemptDto>(TestJson.Options);
        var attemptQuestion = examAttempt!.Questions.Single(q => q.QuestionId == fixture.QuestionId);
        attemptQuestion.Difficulty.Should().Be("Hard");
        attemptQuestion.TextbookReference.Should().Be("Unit 3, Q12");
    }

    [Fact]
    public async Task MissingValue_IsNull()
    {
        var fixture = await SeedFixtureAsync(
            lessonTextbookReference: null,
            lessonEstimatedDuration: null,
            exerciseDifficulty: null,
            questionDifficulty: "",
            questionTextbookReference: null);

        using var client = _factory.CreateAuthenticatedClient(fixture.StudentId, "student");

        // 1. Lesson summary: missing values must remain null, never invented
        var unitsResp = await client.GetAsync($"/api/v1/subjects/{fixture.SubjectId}/units");
        unitsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var units = await unitsResp.Content.ReadFromJsonAsync<List<UnitDto>>(TestJson.Options);
        var lessonSummary = units!.Single().Lessons.Single(l => l.Id == fixture.LessonId);
        lessonSummary.TextbookReference.Should().BeNull();
        lessonSummary.EstimatedDuration.Should().BeNull();

        // 2. Lesson detail (DTO + raw JSON)
        var lessonResp = await client.GetAsync($"/api/v1/lessons/{fixture.LessonId}");
        lessonResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var lessonJson = await lessonResp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(lessonJson))
        {
            AssertNullOrAbsent(doc.RootElement, "textbookReference");
            AssertNullOrAbsent(doc.RootElement, "estimatedDuration");
        }
        var lessonDetail = JsonSerializer.Deserialize<LessonDetailDto>(lessonJson, TestJson.Options);
        lessonDetail!.TextbookReference.Should().BeNull();
        lessonDetail.EstimatedDuration.Should().BeNull();

        // 3. Exercise detail (DTO + raw JSON)
        var exerciseResp = await client.GetAsync($"/api/v1/exercises/{fixture.ExerciseId}");
        exerciseResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var exerciseJson = await exerciseResp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(exerciseJson))
        {
            AssertNullOrAbsent(doc.RootElement, "difficulty");
        }
        var exerciseDetail = JsonSerializer.Deserialize<ExerciseDetailDto>(exerciseJson, TestJson.Options);
        exerciseDetail!.Difficulty.Should().BeNull();

        // 4. Quiz question + submission feedback
        var startQuizResp = await client.PostAsync($"/api/v1/quizzes/{fixture.QuizId}/attempts", null);
        startQuizResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedQuiz = await startQuizResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var quizAttemptResp = await client.GetAsync($"/api/v1/quizzes/{fixture.QuizId}/attempts/{startedQuiz!.AttemptId}");
        quizAttemptResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var quizAttemptJson = await quizAttemptResp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(quizAttemptJson))
        {
            var qElem = doc.RootElement.GetProperty("questions")[0];
            AssertNullOrAbsent(qElem, "textbookReference");
            AssertNullOrAbsent(qElem, "difficulty");
        }
        var quizAttempt = JsonSerializer.Deserialize<QuizAttemptDto>(quizAttemptJson, TestJson.Options);
        quizAttempt!.Questions.Single().TextbookReference.Should().BeNull();
        quizAttempt.Questions.Single().Difficulty.Should().BeNull();

        var submitQuizResp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{fixture.QuizId}/attempts/{startedQuiz.AttemptId}/submit",
            new QuizSubmitRequest([new QuizSubmittedAnswerDto(fixture.QuestionId, fixture.CorrectOptionId)]));
        submitQuizResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var quizSubmit = await submitQuizResp.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        quizSubmit!.Feedback.Single().TextbookReference.Should().BeNull();

        // 5. Mock exam detail + attempt
        var examResp = await client.GetAsync($"/api/v1/mock-exams/{fixture.MockExamId}");
        examResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var examJson = await examResp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(examJson))
        {
            var qElem = doc.RootElement.GetProperty("questions")[0];
            AssertNullOrAbsent(qElem, "textbookReference");
            AssertNullOrAbsent(qElem, "difficulty");
        }
        var examDetail = JsonSerializer.Deserialize<MockExamDetailDto>(examJson, TestJson.Options);
        examDetail!.Questions.Single().TextbookReference.Should().BeNull();
        examDetail.Questions.Single().Difficulty.Should().BeNull();

        var startExamResp = await client.PostAsync($"/api/v1/mock-exams/{fixture.MockExamId}/attempts", null);
        startExamResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var startedExam = await startExamResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        var examAttemptResp = await client.GetAsync($"/api/v1/mock-exams/{fixture.MockExamId}/attempts/{startedExam!.AttemptId}");
        examAttemptResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var examAttempt = await examAttemptResp.Content.ReadFromJsonAsync<MockExamAttemptDto>(TestJson.Options);
        examAttempt!.Questions.Single().TextbookReference.Should().BeNull();
        examAttempt.Questions.Single().Difficulty.Should().BeNull();
    }

    private static void AssertNullOrAbsent(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop))
        {
            prop.ValueKind.Should().Be(JsonValueKind.Null,
                $"missing field '{propertyName}' must be omitted or null, never invented");
        }
    }

    private sealed record SeededFixture(
        Guid StudentId,
        Guid SubjectId,
        Guid LessonId,
        Guid ExerciseId,
        Guid QuestionId,
        Guid CorrectOptionId,
        Guid QuizId,
        Guid MockExamId);

    private async Task<SeededFixture> SeedFixtureAsync(
        string? lessonTextbookReference,
        int? lessonEstimatedDuration,
        string? exerciseDifficulty,
        string questionDifficulty,
        string? questionTextbookReference)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var now = DateTime.UtcNow;
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"h2_stu_{studentId:N}@codebac.test",
            FullName = "H2 Student",
            Role = UserRole.Student,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = now
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            LeaderboardOptIn = true,
            CreatedAt = now
        });

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة H2",
            TitleEn = $"H2 Subject {Guid.NewGuid():N}",
            CreatedAt = now
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة H2",
            TitleEn = "H2 Unit",
            OrderIndex = 1,
            CreatedAt = now
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس H2",
            TitleEn = "H2 Lesson",
            Content = "H2 Content",
            TextbookReference = lessonTextbookReference,
            EstimatedDuration = lessonEstimatedDuration,
            OrderIndex = 1,
            CreatedAt = now
        };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "H2 Exercise",
            Description = "Print 1",
            StarterCode = "",
            SolutionCode = "print(1)",
            Difficulty = exerciseDifficulty,
            OrderIndex = 1,
            CreatedAt = now
        };
        var question = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = "H2 Question?",
            QuestionType = "MultipleChoice",
            Difficulty = questionDifficulty,
            TextbookReference = questionTextbookReference,
            Explanation = "H2 Explanation",
            CreatedAt = now
        };
        var optRight = new AnswerOption
        {
            Id = Guid.NewGuid(),
            QuestionId = question.Id,
            OptionText = "Right",
            IsCorrect = true,
            CreatedAt = now
        };
        var optWrong = new AnswerOption
        {
            Id = Guid.NewGuid(),
            QuestionId = question.Id,
            OptionText = "Wrong",
            IsCorrect = false,
            CreatedAt = now
        };
        question.Options.Add(optRight);
        question.Options.Add(optWrong);

        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "H2 Quiz",
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = now
        };
        var mockExam = new MockExam
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            Title = "H2 Mock Exam",
            DurationMinutes = 30,
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = now
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.Questions.Add(question);
        db.Quizzes.Add(quiz);
        db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = question.Id, OrderIndex = 1 });
        db.MockExams.Add(mockExam);
        db.MockExamQuestions.Add(new MockExamQuestion { ExamId = mockExam.Id, QuestionId = question.Id, OrderIndex = 1 });

        await db.SaveChangesAsync();

        return new SeededFixture(
            studentId,
            subject.Id,
            lesson.Id,
            exercise.Id,
            question.Id,
            optRight.Id,
            quiz.Id,
            mockExam.Id);
    }
}
