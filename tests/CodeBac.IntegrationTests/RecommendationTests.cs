using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class RecommendationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public RecommendationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task WeakTopic_ProducesCandidate()
    {
        Guid studentId;
        Guid quizId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, _, lesson, quiz, _) = await SeedUnitWithQuizAsync(db, questionCount: 5);
            quizId = quiz.Id;
            lessonId = lesson.Id;
        }

        var client = _factory.CreateAuthenticatedClient(studentId);

        // Start & submit quiz with 5/5 wrong answers -> triggers weak topic + backend recommendation refresh
        var startResp = await client.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var allocated = await db.QuizAnswers
                .Include(a => a.Question)
                    .ThenInclude(q => q.Options)
                .Where(a => a.AttemptId == started!.AttemptId)
                .ToListAsync();

            var wrongAnswers = allocated
                .Select(a => new QuizSubmittedAnswerDto(a.QuestionId, a.Question.Options.First(o => !o.IsCorrect).Id))
                .ToList();

            var submitResp = await client.PostAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{started!.AttemptId}/submit",
                new QuizSubmitRequest(wrongAnswers));
            submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using (var verifyScope = _factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var recs = await db.LearningRecommendations
                .AsNoTracking()
                .Where(r => r.StudentId == studentId)
                .ToListAsync();

            recs.Should().NotBeEmpty("a weak topic must produce at least one persisted recommendation candidate");
            recs.Should().Contain(r => r.LessonId == lessonId && r.Reason.Contains("WEAK_TOPIC"));
        }
    }

    [Fact]
    public async Task MockExamWeakTopic_ProducesCandidate()
    {
        Guid studentId;
        Guid examId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (subject, _, lesson, _, questions) = await SeedUnitWithQuizAsync(db, questionCount: 5);
            lessonId = lesson.Id;

            var exam = new MockExam
            {
                SubjectId = subject.Id,
                Title = $"D1 Mock Exam {Guid.NewGuid():N}",
                DurationMinutes = 30,
                MaxAttempts = 3,
                ScorePolicy = "Highest",
                CreatedAt = DateTime.UtcNow
            };
            db.MockExams.Add(exam);
            for (var i = 0; i < questions.Count; i++)
            {
                db.MockExamQuestions.Add(new MockExamQuestion
                {
                    ExamId = exam.Id,
                    QuestionId = questions[i].Id,
                    OrderIndex = i + 1
                });
            }
            await db.SaveChangesAsync();
            examId = exam.Id;
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var startResp = await client.PostAsync($"/api/v1/mock-exams/{examId}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var allocated = await db.MockExamAnswers
                .Include(a => a.Question)
                    .ThenInclude(q => q.Options)
                .Where(a => a.AttemptId == started!.AttemptId)
                .ToListAsync();

            var wrongAnswers = allocated
                .Select(a => new MockExamSubmittedAnswerDto(a.QuestionId, a.Question.Options.First(o => !o.IsCorrect).Id))
                .ToList();

            var submitResp = await client.PostAsJsonAsync(
                $"/api/v1/mock-exams/{examId}/attempts/{started!.AttemptId}/submit",
                new MockExamSubmitRequest(wrongAnswers));
            submitResp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var recs = await verifyDb.LearningRecommendations
            .AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .ToListAsync();

        recs.Should().ContainSingle(r => r.LessonId == lessonId && r.Reason.Contains("WEAK_TOPIC"));
    }

    [Fact]
    public async Task DeterministicRanking_PersistsRows()
    {
        Guid studentId;
        Guid severeLessonId;
        Guid moderateLessonId;
        Guid siblingLessonId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);

            // Severe weak topic: 5/5 incorrect (100% error rate)
            var (subject, unitA, severeLesson, severeQuiz, severeQuestions) = await SeedUnitWithQuizAsync(db, questionCount: 5, unitOrder: 2);
            severeLessonId = severeLesson.Id;

            // Uncompleted sibling lesson in unitA
            var sibling = new Lesson
            {
                UnitId = unitA.Id,
                TitleAr = "درس شقيق",
                TitleEn = "Sibling Lesson",
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(sibling);
            await db.SaveChangesAsync();
            siblingLessonId = sibling.Id;

            // Moderate weak topic: 3/5 incorrect (60% error rate)
            var (_, _, moderateLesson, moderateQuiz, moderateQuestions) = await SeedUnitWithQuizAsync(db, questionCount: 5, existingSubject: subject, unitOrder: 1);
            moderateLessonId = moderateLesson.Id;

            await SeedSubmittedQuizAnswersAsync(db, studentId, severeQuiz.Id, severeQuestions, wrongCount: 5);
            await SeedSubmittedQuizAnswersAsync(db, studentId, moderateQuiz.Id, moderateQuestions, wrongCount: 3);
        }

        using var recScope = _factory.Services.CreateScope();
        var recService = recScope.ServiceProvider.GetRequiredService<IRecommendationService>();
        var ranked = await recService.RefreshRecommendationsAsync(studentId);

        ranked.Should().HaveCount(3);
        // Severe weak lesson (100%) first, moderate weak lesson (60%) second, unit reinforcement sibling third
        ranked[0].LessonId.Should().Be(severeLessonId);
        ranked[1].LessonId.Should().Be(moderateLessonId);
        ranked[2].LessonId.Should().Be(siblingLessonId);

        // Verify persisted rows in LEARNING_RECOMMENDATIONS match the deterministic newest-first order
        var dbVerify = recScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var persisted = await dbVerify.LearningRecommendations
            .AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        persisted.Select(r => r.LessonId).Should().Equal(severeLessonId, moderateLessonId, siblingLessonId);
    }

    [Fact]
    public async Task Retry_NoDuplicates()
    {
        Guid studentId;
        Guid lessonId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, _, lesson, quiz, questions) = await SeedUnitWithQuizAsync(db, questionCount: 5);
            lessonId = lesson.Id;
            await SeedSubmittedQuizAnswersAsync(db, studentId, quiz.Id, questions, wrongCount: 4);
        }

        // Refresh three times sequentially + concurrently to guarantee zero duplicates
        for (var i = 0; i < 3; i++)
        {
            using var s = _factory.Services.CreateScope();
            var svc = s.ServiceProvider.GetRequiredService<IRecommendationService>();
            await svc.RefreshRecommendationsAsync(studentId);
        }

        var concurrent = Enumerable.Range(0, 4).Select(async _ =>
        {
            using var s = _factory.Services.CreateScope();
            var svc = s.ServiceProvider.GetRequiredService<IRecommendationService>();
            return await svc.RefreshRecommendationsAsync(studentId);
        });
        await Task.WhenAll(concurrent);

        using var verifyScope = _factory.Services.CreateScope();
        var dbVerify = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var rows = await dbVerify.LearningRecommendations
            .AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .ToListAsync();

        rows.Should().ContainSingle(r => r.LessonId == lessonId);
        rows.Select(r => r.LessonId).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task CompletedLessons_Excluded()
    {
        Guid studentId;
        Guid weakLessonId;
        Guid uncompletedSiblingId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, unit, weakLesson, quiz, questions) = await SeedUnitWithQuizAsync(db, questionCount: 5);
            weakLessonId = weakLesson.Id;

            var sibling = new Lesson
            {
                UnitId = unit.Id,
                TitleAr = "درس غير مكتمل",
                TitleEn = "Uncompleted Sibling",
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(sibling);
            await db.SaveChangesAsync();
            uncompletedSiblingId = sibling.Id;

            await SeedSubmittedQuizAnswersAsync(db, studentId, quiz.Id, questions, wrongCount: 5);

            // Mark the weak lesson itself as Completed
            db.Progresses.Add(new Progress
            {
                StudentId = studentId,
                LessonId = weakLessonId,
                Status = ProgressStatus.Completed,
                CompletionPercentage = 100m,
                LastAccessedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var recScope = _factory.Services.CreateScope();
        var svc = recScope.ServiceProvider.GetRequiredService<IRecommendationService>();
        var recs = await svc.RefreshRecommendationsAsync(studentId);

        recs.Should().NotContain(r => r.LessonId == weakLessonId, "completed lessons must be excluded");
        recs.Should().ContainSingle(r => r.LessonId == uncompletedSiblingId);

        // Once sibling is also completed, recommendations become empty cleanly
        var dbUpdate = recScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        dbUpdate.Progresses.Add(new Progress
        {
            StudentId = studentId,
            LessonId = uncompletedSiblingId,
            Status = ProgressStatus.Completed,
            CompletionPercentage = 100m,
            LastAccessedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await dbUpdate.SaveChangesAsync();

        var afterAllCompleted = await svc.RefreshRecommendationsAsync(studentId);
        afterAllCompleted.Should().BeEmpty();

        var persistedAfter = await dbUpdate.LearningRecommendations
            .AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .ToListAsync();
        persistedAfter.Should().BeEmpty();
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"d1_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"D1 Student {id:N}",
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

    private static async Task<(Subject Subject, Unit Unit, Lesson Lesson, Quiz Quiz, List<Question> Questions)>
        SeedUnitWithQuizAsync(
            CodeBacDbContext db,
            int questionCount,
            Subject? existingSubject = null,
            int unitOrder = 1)
    {
        Subject subject;
        if (existingSubject is not null)
        {
            subject = existingSubject;
        }
        else
        {
            subject = new Subject
            {
                TitleAr = "مادة D1",
                TitleEn = $"D1 Subject {Guid.NewGuid():N}",
                CreatedAt = DateTime.UtcNow
            };
            db.Subjects.Add(subject);
        }

        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = $"وحدة D1 {unitOrder}",
            TitleEn = $"D1 Unit {unitOrder}",
            OrderIndex = unitOrder,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = $"درس D1 {unitOrder}",
            TitleEn = $"D1 Lesson {unitOrder}",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var quiz = new Quiz
        {
            LessonId = lesson.Id,
            Title = $"D1 Quiz {Guid.NewGuid():N}",
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };

        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Quizzes.Add(quiz);

        var questions = new List<Question>();
        for (var i = 0; i < questionCount; i++)
        {
            var q = new Question
            {
                LessonId = lesson.Id,
                QuestionText = $"D1 Q{i + 1}",
                QuestionType = "MultipleChoice",
                Difficulty = "Medium",
                CreatedAt = DateTime.UtcNow
            };
            q.Options.Add(new AnswerOption { OptionText = "Right", IsCorrect = true, CreatedAt = DateTime.UtcNow });
            q.Options.Add(new AnswerOption { OptionText = "Wrong", IsCorrect = false, CreatedAt = DateTime.UtcNow });
            db.Questions.Add(q);
            db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = q.Id, OrderIndex = i + 1 });
            questions.Add(q);
        }

        await db.SaveChangesAsync();
        return (subject, unit, lesson, quiz, questions);
    }

    private static async Task SeedSubmittedQuizAnswersAsync(
        CodeBacDbContext db,
        Guid studentId,
        Guid quizId,
        List<Question> questions,
        int wrongCount)
    {
        var attempt = new QuizAttempt
        {
            StudentId = studentId,
            QuizId = quizId,
            AttemptNumber = 1,
            MaxScore = questions.Count * 5,
            Score = (questions.Count - wrongCount) * 5,
            Status = QuizAttemptStatus.Submitted,
            StartedAt = DateTime.UtcNow.AddMinutes(-5),
            SubmittedAt = DateTime.UtcNow
        };
        db.QuizAttempts.Add(attempt);

        for (var i = 0; i < questions.Count; i++)
        {
            var isCorrect = i >= wrongCount;
            var opt = questions[i].Options.First(o => o.IsCorrect == isCorrect);
            db.QuizAnswers.Add(new QuizAnswer
            {
                AttemptId = attempt.Id,
                QuestionId = questions[i].Id,
                SelectedOptionId = opt.Id,
                IsCorrect = isCorrect
            });
        }

        await db.SaveChangesAsync();
    }
}

