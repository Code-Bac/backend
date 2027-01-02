using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Controllers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class PointsInvariantTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public PointsInvariantTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void AllPointAwardingControllers_DependOnIPointsService()
    {
        var mockExamCtorParams = typeof(MockExamsController)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType);

        mockExamCtorParams.Should().Contain(typeof(IPointsService),
            "MockExamsController must delegate all ledger writes to IPointsService");
    }

    [Theory]
    [InlineData("lesson")]
    [InlineData("exercise")]
    [InlineData("quiz")]
    [InlineData("mockexam")]
    public async Task ActionAwardsExactlyOnce_AndMatchesLedger(string activityType)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        int firstAward;
        int secondAward;

        switch (activityType)
        {
            case "lesson":
            {
                var (_, _, lesson) = await SeedCurriculumHierarchyAsync(db);
                var r1 = await client.PatchAsJsonAsync(
                    $"/api/v1/lessons/{lesson.Id}/progress",
                    new ProgressUpdateDto(ProgressStatus.Completed),
                    TestJson.Options);
                r1.StatusCode.Should().Be(HttpStatusCode.OK);
                using (var doc1 = JsonDocument.Parse(await r1.Content.ReadAsStringAsync()))
                {
                    firstAward = doc1.RootElement.GetProperty("pointsAwarded").GetInt32();
                }

                var r2 = await client.PatchAsJsonAsync(
                    $"/api/v1/lessons/{lesson.Id}/progress",
                    new ProgressUpdateDto(ProgressStatus.Completed),
                    TestJson.Options);
                r2.StatusCode.Should().Be(HttpStatusCode.OK);
                using (var doc2 = JsonDocument.Parse(await r2.Content.ReadAsStringAsync()))
                {
                    secondAward = doc2.RootElement.GetProperty("pointsAwarded").GetInt32();
                }
                break;
            }
            case "exercise":
            {
                var (_, _, lesson) = await SeedCurriculumHierarchyAsync(db);
                var exercise = new Exercise
                {
                    LessonId = lesson.Id,
                    Title = "Points Exercise",
                    Description = "Print 42",
                    SolutionCode = "print(42)",
                    Difficulty = "Easy",
                    OrderIndex = 1,
                    CreatedAt = DateTime.UtcNow
                };
                db.Exercises.Add(exercise);
                db.ExerciseTestCases.Add(new ExerciseTestCase
                {
                    ExerciseId = exercise.Id,
                    Input = "",
                    ExpectedOutput = "42",
                    IsHidden = false,
                    OrderIndex = 1
                });
                await db.SaveChangesAsync();

                var r1 = await client.PostAsJsonAsync(
                    $"/api/v1/exercises/{exercise.Id}/submit",
                    new SubmitExerciseRequest("print(42)"));
                r1.StatusCode.Should().Be(HttpStatusCode.OK);
                var dto1 = await r1.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
                dto1!.IsCorrect.Should().BeTrue();
                firstAward = dto1.PointsAwarded;

                var r2 = await client.PostAsJsonAsync(
                    $"/api/v1/exercises/{exercise.Id}/submit",
                    new SubmitExerciseRequest("print(42)"));
                r2.StatusCode.Should().Be(HttpStatusCode.OK);
                var dto2 = await r2.Content.ReadFromJsonAsync<SubmissionResultDto>(TestJson.Options);
                dto2!.IsCorrect.Should().BeTrue();
                secondAward = dto2.PointsAwarded;
                break;
            }
            case "quiz":
            {
                var (_, _, lesson) = await SeedCurriculumHierarchyAsync(db);
                var (quiz, question, correctOption) = await SeedQuizWithOneQuestionAsync(db, lesson.Id);

                firstAward = await RunQuizAttemptAsync(client, quiz.Id, question.Id, correctOption.Id);
                secondAward = await RunQuizAttemptAsync(client, quiz.Id, question.Id, correctOption.Id);
                break;
            }
            case "mockexam":
            {
                var (subject, _, lesson) = await SeedCurriculumHierarchyAsync(db);
                var (exam, question, correctOption) = await SeedMockExamWithOneQuestionAsync(db, subject.Id, lesson.Id);

                firstAward = await RunMockExamAttemptAsync(client, exam.Id, question.Id, correctOption.Id);
                secondAward = await RunMockExamAttemptAsync(client, exam.Id, question.Id, correctOption.Id);
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(activityType));
        }

        firstAward.Should().BeGreaterThan(0);
        secondAward.Should().Be(0, "replaying the same activity must never award duplicate points");

        await AssertLedgerMatchesProfileAsync(studentId, expectedMinimumTotal: firstAward);
    }

    [Fact]
    public async Task ConcurrentDuplicate_OneAward()
    {
        Guid studentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);

            // Ensure at least one milestone badge exists at <= 100 points so concurrent badge grants are exercised.
            if (!await db.Badges.AnyAsync(b => b.PointsThreshold <= 100))
            {
                db.Badges.Add(new Badge
                {
                    Title = $"Concurrent Badge {Guid.NewGuid():N}",
                    Description = "Concurrent test badge",
                    Level = BadgeLevel.Bronze,
                    PointsThreshold = 100,
                    CreatedAt = DateTime.UtcNow
                });
                await db.SaveChangesAsync();
            }
        }

        var reason = $"concurrent_test:{Guid.NewGuid():N}";
        var now = DateTime.UtcNow;

        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            using var scope = _factory.Services.CreateScope();
            var pointsService = scope.ServiceProvider.GetRequiredService<IPointsService>();
            return await pointsService.AwardOnceAsync(studentId, 100, reason, now);
        });

        var results = await Task.WhenAll(tasks);

        results.Sum().Should().Be(100, "only one concurrent writer may win the unique reason key");
        results.Count(r => r == 100).Should().Be(1);
        results.Count(r => r == 0).Should().Be(7);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var rows = await verifyDb.PointsTransactions
            .AsNoTracking()
            .Where(t => t.StudentId == studentId && t.Reason == reason)
            .ToListAsync();
        rows.Should().HaveCount(1);
        rows[0].Points.Should().Be(100);

        await AssertLedgerMatchesProfileAsync(studentId, expectedExactTotal: 100);
    }

    [Fact]
    public async Task TotalsMatchLedger()
    {
        Guid studentId;
        Guid manualLessonId;
        Guid exerciseId;
        Guid quizId;
        Guid quizQuestionId;
        Guid quizCorrectOptionId;
        Guid examId;
        Guid examQuestionId;
        Guid examCorrectOptionId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);

            var (subject, unit, lesson) = await SeedCurriculumHierarchyAsync(db);

            var manualLesson = new Lesson
            {
                UnitId = unit.Id,
                TitleAr = "درس يدوي",
                TitleEn = "Manual Lesson",
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(manualLesson);
            await db.SaveChangesAsync();
            manualLessonId = manualLesson.Id;

            var exercise = new Exercise
            {
                LessonId = lesson.Id,
                Title = "Totals Exercise",
                Description = "Print ok",
                SolutionCode = "print('ok')",
                Difficulty = "Easy",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(exercise);
            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                ExerciseId = exercise.Id,
                Input = "",
                ExpectedOutput = "ok",
                IsHidden = false,
                OrderIndex = 1
            });
            await db.SaveChangesAsync();
            exerciseId = exercise.Id;

            var (quiz, qQ, qOpt) = await SeedQuizWithOneQuestionAsync(db, lesson.Id);
            quizId = quiz.Id;
            quizQuestionId = qQ.Id;
            quizCorrectOptionId = qOpt.Id;

            var (exam, eQ, eOpt) = await SeedMockExamWithOneQuestionAsync(db, subject.Id, lesson.Id);
            examId = exam.Id;
            examQuestionId = eQ.Id;
            examCorrectOptionId = eOpt.Id;
        }

        var client = _factory.CreateAuthenticatedClient(studentId);

        // 1. Solve exercise (also auto-completes lesson 1 with +10 bonus)
        var exResp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exerciseId}/submit",
            new SubmitExerciseRequest("print('ok')"));
        exResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. Pass quiz
        var quizPoints = await RunQuizAttemptAsync(client, quizId, quizQuestionId, quizCorrectOptionId);
        quizPoints.Should().BeGreaterThan(0);

        // 3. Complete no-exercise manual lesson (+10)
        var lessonResp = await client.PatchAsJsonAsync(
            $"/api/v1/lessons/{manualLessonId}/progress",
            new ProgressUpdateDto(ProgressStatus.Completed),
            TestJson.Options);
        lessonResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. Submit mock exam
        var examPoints = await RunMockExamAttemptAsync(client, examId, examQuestionId, examCorrectOptionId);
        examPoints.Should().Be(5);

        // 5. Batch call with duplicate reasons inside the same batch
        using (var batchScope = _factory.Services.CreateScope())
        {
            var pointsService = batchScope.ServiceProvider.GetRequiredService<IPointsService>();
            var dupKey = $"batch_dup:{Guid.NewGuid():N}";
            var awarded = await pointsService.AwardBatchOnceAsync(
                studentId,
                [(15, dupKey), (15, dupKey)],
                DateTime.UtcNow);
            awarded.Should().Be(15);
        }

        await AssertLedgerMatchesProfileAsync(studentId, expectedMinimumTotal: 40);
    }

    private async Task AssertLedgerMatchesProfileAsync(
        Guid studentId,
        int? expectedExactTotal = null,
        int? expectedMinimumTotal = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var profile = await db.StudentProfiles
            .AsNoTracking()
            .SingleAsync(p => p.StudentId == studentId);

        var ledger = await db.PointsTransactions
            .AsNoTracking()
            .Where(t => t.StudentId == studentId)
            .ToListAsync();

        var ledgerSum = ledger.Sum(t => t.Points);
        profile.TotalPoints.Should().Be(ledgerSum, "STUDENT_PROFILES.total_points must always equal SUM(POINTS_TRANSACTIONS.points)");

        ledger.Select(t => t.Reason).Should().OnlyHaveUniqueItems("every (student_id, reason) key must appear at most once");

        if (expectedExactTotal.HasValue)
        {
            profile.TotalPoints.Should().Be(expectedExactTotal.Value);
        }

        if (expectedMinimumTotal.HasValue)
        {
            profile.TotalPoints.Should().BeGreaterThanOrEqualTo(expectedMinimumTotal.Value);
        }
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"pts_{studentId:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"Points Student {studentId:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            LeaderboardOptIn = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return studentId;
    }

    private static async Task<(Subject, Unit, Lesson)> SeedCurriculumHierarchyAsync(CodeBacDbContext db)
    {
        var subject = new Subject
        {
            TitleAr = "مادة النقاط",
            TitleEn = $"Pts Subject {Guid.NewGuid():N}",
            Description = "Test subject",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = "وحدة النقاط",
            TitleEn = "Pts Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = "درس النقاط",
            TitleEn = "Pts Lesson",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return (subject, unit, lesson);
    }

    private static async Task<(Quiz, Question, AnswerOption)> SeedQuizWithOneQuestionAsync(
        CodeBacDbContext db,
        Guid lessonId)
    {
        var quiz = new Quiz
        {
            LessonId = lessonId,
            Title = "Pts Quiz",
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        var question = new Question
        {
            LessonId = lessonId,
            QuestionText = "2 + 2 = ?",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = DateTime.UtcNow
        };
        var correct = new AnswerOption
        {
            QuestionId = question.Id,
            OptionText = "4",
            IsCorrect = true,
            CreatedAt = DateTime.UtcNow
        };
        var wrong = new AnswerOption
        {
            QuestionId = question.Id,
            OptionText = "5",
            IsCorrect = false,
            CreatedAt = DateTime.UtcNow
        };

        db.Quizzes.Add(quiz);
        db.Questions.Add(question);
        db.AnswerOptions.AddRange(correct, wrong);
        db.QuizQuestions.Add(new QuizQuestion
        {
            QuizId = quiz.Id,
            QuestionId = question.Id,
            OrderIndex = 1
        });
        await db.SaveChangesAsync();

        return (quiz, question, correct);
    }

    private static async Task<(MockExam, Question, AnswerOption)> SeedMockExamWithOneQuestionAsync(
        CodeBacDbContext db,
        Guid subjectId,
        Guid lessonId)
    {
        var exam = new MockExam
        {
            SubjectId = subjectId,
            Title = "Pts Mock Exam",
            DurationMinutes = 30,
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        var question = new Question
        {
            LessonId = lessonId,
            QuestionText = "3 + 3 = ?",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = DateTime.UtcNow
        };
        var correct = new AnswerOption
        {
            QuestionId = question.Id,
            OptionText = "6",
            IsCorrect = true,
            CreatedAt = DateTime.UtcNow
        };
        var wrong = new AnswerOption
        {
            QuestionId = question.Id,
            OptionText = "7",
            IsCorrect = false,
            CreatedAt = DateTime.UtcNow
        };

        db.MockExams.Add(exam);
        db.Questions.Add(question);
        db.AnswerOptions.AddRange(correct, wrong);
        db.MockExamQuestions.Add(new MockExamQuestion
        {
            ExamId = exam.Id,
            QuestionId = question.Id,
            OrderIndex = 1
        });
        await db.SaveChangesAsync();

        return (exam, question, correct);
    }

    private static async Task<int> RunQuizAttemptAsync(
        HttpClient client,
        Guid quizId,
        Guid questionId,
        Guid correctOptionId)
    {
        var startResp = await client.PostAsync($"/api/v1/quizzes/{quizId}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quizId}/attempts/{started!.AttemptId}/submit",
            new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitted = await submitResp.Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        return submitted!.PointsAwarded;
    }

    private static async Task<int> RunMockExamAttemptAsync(
        HttpClient client,
        Guid examId,
        Guid questionId,
        Guid correctOptionId)
    {
        var startResp = await client.PostAsync($"/api/v1/mock-exams/{examId}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/mock-exams/{examId}/attempts/{started!.AttemptId}/submit",
            new MockExamSubmitRequest([new MockExamSubmittedAnswerDto(questionId, correctOptionId)]));
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitted = await submitResp.Content.ReadFromJsonAsync<MockExamResultDto>(TestJson.Options);
        return submitted!.PointsAwarded;
    }
}
