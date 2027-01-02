using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Sprint 5 feature tests: weak-topic diagnostics, hints allocator, AI tutor proxy,
/// student dashboard and profile endpoints.
/// </summary>
public class Sprint5ProgressTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public Sprint5ProgressTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private async Task<Guid> CreateStudentAsync(CodeBacDbContext db, Guid studentId, int totalPoints = 0)
    {
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"s5_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Sprint5 Student {studentId:N}",
            CreatedAt = DateTime.UtcNow
        });

        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = totalPoints,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
        return studentId;
    }

    private async Task<(Lesson Lesson, Quiz Quiz, List<Question> Questions)> CreateQuizWithQuestionsAsync(
        CodeBacDbContext db, Guid lessonId, int questionCount)
    {
        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            Title = "Sprint5 Quiz",
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        db.Quizzes.Add(quiz);

        var questions = new List<Question>();
        for (var i = 0; i < questionCount; i++)
        {
            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lessonId,
                QuestionText = $"Question {i}",
                QuestionType = "MultipleChoice",
                Difficulty = "Medium",
                CreatedAt = DateTime.UtcNow
            };
            for (var option = 0; option < 3; option++)
            {
                question.Options.Add(new AnswerOption
                {
                    Id = Guid.NewGuid(),
                    OptionText = $"Option {option}",
                    IsCorrect = option == 0,
                    CreatedAt = DateTime.UtcNow
                });
            }
            questions.Add(question);
            db.Questions.Add(question);
        }

        await db.SaveChangesAsync();
        return (db.Lessons.First(l => l.Id == lessonId), quiz, questions);
    }

    private async Task<Lesson> CreateCurriculumAsync(CodeBacDbContext db, string suffix)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"Subject {suffix}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = $"Unit {suffix}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = $"Lesson {suffix}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }

    private async Task SeedSubmittedAttemptAsync(
        CodeBacDbContext db, Guid studentId, Quiz quiz, List<Question> questions, int incorrectCount)
    {
        var attempt = new QuizAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            QuizId = quiz.Id,
            Status = QuizAttemptStatus.Submitted,
            AttemptNumber = 1,
            Score = (questions.Count - incorrectCount) * 5,
            MaxScore = questions.Count * 5,
            StartedAt = DateTime.UtcNow.AddMinutes(-10),
            SubmittedAt = DateTime.UtcNow.AddMinutes(-5),
            CreatedAt = DateTime.UtcNow.AddMinutes(-10)
        };
        db.QuizAttempts.Add(attempt);

        for (var i = 0; i < questions.Count; i++)
        {
            var wrongOption = questions[i].Options.First(o => !o.IsCorrect).Id;
            db.QuizAnswers.Add(new QuizAnswer
            {
                AttemptId = attempt.Id,
                QuestionId = questions[i].Id,
                SelectedOptionId = i < incorrectCount ? wrongOption : questions[i].Options.First(o => o.IsCorrect).Id,
                IsCorrect = i >= incorrectCount,
                CreatedAt = DateTime.UtcNow.AddMinutes(-5)
            });
        }

        await db.SaveChangesAsync();
    }

    // ── Weak topics (Task BE-12) ───────────────────────────────────────

    [Fact]
    public async Task WeakTopics_FlagsLessonsAboveThreshold_WithMeaningfulSample()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());

        var weakLesson = await CreateCurriculumAsync(db, "Weak");
        var (_, weakQuiz, weakQuestions) = await CreateQuizWithQuestionsAsync(db, weakLesson.Id, questionCount: 5);
        await SeedSubmittedAttemptAsync(db, studentId, weakQuiz, weakQuestions, incorrectCount: 3); // 60% error rate

        var strongLesson = await CreateCurriculumAsync(db, "Strong");
        var (_, strongQuiz, strongQuestions) = await CreateQuizWithQuestionsAsync(db, strongLesson.Id, questionCount: 5);
        await SeedSubmittedAttemptAsync(db, studentId, strongQuiz, strongQuestions, incorrectCount: 0); // 0% error rate

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/progress/weak-topics");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var paged = await response.Content.ReadFromJsonAsync<PagedResult<WeakTopicDto>>(TestJson.Options);
        var topics = paged!.Items;
        topics.Should().ContainSingle(t => t.LessonId == weakLesson.Id);
        topics.Single(t => t.LessonId == weakLesson.Id).ErrorRate.Should().Be(0.60m);
        topics.Should().NotContain(t => t.LessonId == strongLesson.Id);
        topics.Single().UnitId.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public async Task WeakTopics_IgnoresLessonsBelowMinimumSampleSize()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());

        var lesson = await CreateCurriculumAsync(db, "SmallSample");
        var (_, quiz, questions) = await CreateQuizWithQuestionsAsync(db, lesson.Id, questionCount: 3);
        await SeedSubmittedAttemptAsync(db, studentId, quiz, questions, incorrectCount: 3); // 100% error but only 3 answers

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/progress/weak-topics");

        var paged = await response.Content.ReadFromJsonAsync<PagedResult<WeakTopicDto>>(TestJson.Options);
        paged!.Items.Should().BeEmpty("sample size of 3 is below the configured minimum of 5");
    }

    [Fact]
    public async Task WeakTopics_ExcludesOtherStudentsData()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var otherStudentId = await CreateStudentAsync(db, Guid.NewGuid());

        var lesson = await CreateCurriculumAsync(db, "Isolation");
        var (_, quiz, questions) = await CreateQuizWithQuestionsAsync(db, lesson.Id, questionCount: 5);
        await SeedSubmittedAttemptAsync(db, otherStudentId, quiz, questions, incorrectCount: 5);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/progress/weak-topics");

        var paged = await response.Content.ReadFromJsonAsync<PagedResult<WeakTopicDto>>(TestJson.Options);
        paged!.Items.Should().BeEmpty("another student's poor performance must not leak into this student's weak topics");
    }

    // ── Progress summary ───────────────────────────────────────────────

    [Fact]
    public async Task ProgressSummary_ComputesCompletionFromLessonStatuses()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid(), totalPoints: 72);

        var completed = await CreateCurriculumAsync(db, "SummaryCompleted");
        var inProgress = await CreateCurriculumAsync(db, "SummaryInProgress");

        db.Progresses.Add(new Progress
        {
            StudentId = studentId, LessonId = completed.Id,
            Status = ProgressStatus.Completed, CompletionPercentage = 100m,
            CreatedAt = DateTime.UtcNow
        });
        db.Progresses.Add(new Progress
        {
            StudentId = studentId, LessonId = inProgress.Id,
            Status = ProgressStatus.InProgress, CompletionPercentage = 40m,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var expectedTotal = await db.Lessons
            .CountAsync(l => !l.IsDeleted && !l.Unit.IsDeleted && !l.Unit.Subject.IsDeleted);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/progress/summary");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var summary = await response.Content.ReadFromJsonAsync<ProgressSummaryDto>(TestJson.Options);
        summary.Should().NotBeNull();
        summary!.CompletedLessons.Should().Be(1);
        summary.InProgressLessons.Should().Be(1);
        summary.TotalLessons.Should().Be(expectedTotal);
        summary.CurriculumCompletionPercentage.Should().Be(Math.Round(100m / expectedTotal, 1));
        summary.TotalPoints.Should().Be(72);
    }

    // ── Dashboard (Task BE-14) ─────────────────────────────────────────

    [Fact]
    public async Task Dashboard_ReturnsUnifiedPayload_WithPointsStreakBadgeAndProgress()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid(), totalPoints: 320);

        db.Streaks.Add(new Streak
        {
            StudentId = studentId,
            CurrentStreak = 4,
            LongestStreak = 9,
            LastLoginDate = DateOnly.FromDateTime(DateTime.UtcNow),
            CreatedAt = DateTime.UtcNow
        });

        // Unique title so this test never collides with the seeder's "Bronze Achiever" natural key.
        var badgeTitle = $"Dashboard Bronze {Guid.NewGuid():N}";
        var badge = new Badge
        {
            Id = Guid.NewGuid(),
            Title = badgeTitle,
            Description = "Earned 100 points",
            Level = BadgeLevel.Bronze,
            PointsThreshold = 100,
            CreatedAt = DateTime.UtcNow
        };
        db.Badges.Add(badge);
        db.StudentBadges.Add(new StudentBadge { StudentId = studentId, BadgeId = badge.Id, EarnedAt = DateTime.UtcNow });

        // 2 of 3 total lessons completed → 66.7%
        var lessonA = await CreateCurriculumAsync(db, "DashA");
        var lessonB = await CreateCurriculumAsync(db, "DashB");
        await CreateCurriculumAsync(db, "DashC");
        foreach (var lesson in new[] { lessonA, lessonB })
        {
            db.Progresses.Add(new Progress
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                LessonId = lesson.Id,
                Status = ProgressStatus.Completed,
                CompletionPercentage = 100m,
                LastAccessedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/users/me/dashboard");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var dashboard = await response.Content.ReadFromJsonAsync<StudentDashboardDto>(TestJson.Options);
        dashboard.Should().NotBeNull();
        dashboard!.TotalPoints.Should().Be(320);
        dashboard.CurrentStreak.Should().Be(4);
        dashboard.LongestStreak.Should().Be(9);
        dashboard.CurrentBadge.Should().NotBeNull();
        dashboard.CurrentBadge!.Title.Should().Be(badgeTitle);
        dashboard.CurrentBadge.Level.Should().Be("Bronze");
        dashboard.CompletedLessons.Should().Be(2);
        dashboard.TotalLessons.Should().BeGreaterThanOrEqualTo(3);
        dashboard.CurriculumCompletionPercentage.Should().BeGreaterThan(0);
        dashboard.WeakTopics.Should().BeEmpty();
    }

    // ── Profile endpoints (Task BE-14) ─────────────────────────────────

    [Fact]
    public async Task GetMe_ReturnsProfile()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid(), totalPoints: 42);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/users/me");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var profile = await response.Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        profile!.UserId.Should().Be(studentId);
        profile.Role.Should().Be("student");
        profile.TotalPoints.Should().Be(42);
        profile.LeaderboardOptIn.Should().BeTrue("StudentProfile.LeaderboardOptIn defaults to true");
    }

    [Fact]
    public async Task UpdateProfile_UpdatesName_GenderAndLeaderboardOptIn()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PutAsJsonAsync("/api/v1/users/profile", new
        {
            fullName = "Renamed Student",
            gender = "Female",
            leaderboardOptIn = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == studentId);
        user.FullName.Should().Be("Renamed Student");
        user.Gender.Should().Be(GenderType.Female);

        var profile = await db.StudentProfiles.AsNoTracking().FirstAsync(p => p.StudentId == studentId);
        profile.LeaderboardOptIn.Should().BeTrue();
    }

    [Fact]
    public async Task LinkingCode_ReturnsExistingCode_AndRegeneratesAfterUse()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());

        var usedCode = "USED" + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
        db.ParentLinkingCodes.Add(new ParentLinkingCode
        {
            StudentId = studentId,
            Code = usedCode,
            IsUsed = true,
            UsedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        // No unused code exists → a fresh one is generated.
        var first = await client.GetAsync("/api/v1/users/me/linking-code");
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstDto = await first.Content.ReadFromJsonAsync<LinkingCodeDto>(TestJson.Options);
        firstDto!.Code.Should().NotBeNullOrWhiteSpace().And.HaveLength(10);
        firstDto.Code.Should().NotBe(usedCode);
        firstDto.IsUsed.Should().BeFalse();

        // The same unused code is returned on the next call (no duplicate generation).
        var second = await client.GetAsync("/api/v1/users/me/linking-code");
        var secondDto = await second.Content.ReadFromJsonAsync<LinkingCodeDto>(TestJson.Options);
        secondDto!.Code.Should().Be(firstDto.Code);

        (await db.ParentLinkingCodes.CountAsync(c => c.StudentId == studentId)).Should().Be(2);
    }

    // ── Socratic hints (Task BE-10) ────────────────────────────────────

    private async Task<(Lesson Lesson, Exercise Exercise)> CreateExerciseWithHintsAsync(CodeBacDbContext db)
    {
        var lesson = await CreateCurriculumAsync(db, "Hints");
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Hinted Exercise",
            Description = "Write a loop",
            StarterCode = "# TODO",
            SolutionCode = "for i in range(3):\n    print(i)",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        db.Exercises.Add(exercise);
        db.Hints.Add(new Hint { ExerciseId = exercise.Id, HintNumber = 1, Content = "Think about the loop condition.", CreatedAt = DateTime.UtcNow });
        db.Hints.Add(new Hint { ExerciseId = exercise.Id, HintNumber = 2, Content = "Pseudo-code: while True: ... break.", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return (lesson, exercise);
    }

    [Fact]
    public async Task RequestHint_ReturnsHint1ThenHint2_ThenRejectsWith409()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var (_, exercise) = await CreateExerciseWithHintsAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var first = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var hint1 = await first.Content.ReadFromJsonAsync<CodeBac.Application.DTOs.Exercises.HintResponseDto>(TestJson.Options);
        hint1!.HintNumber.Should().Be(1);
        hint1.HintsRemaining.Should().Be(1);
        hint1.Content.Should().Contain("loop condition");

        var second = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var hint2 = await second.Content.ReadFromJsonAsync<CodeBac.Application.DTOs.Exercises.HintResponseDto>(TestJson.Options);
        hint2!.HintNumber.Should().Be(2);
        hint2.HintsRemaining.Should().Be(0);

        var third = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        third.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await third.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("title").GetString().Should().Be("HINT_LIMIT_REACHED");

        var logged = await db.AiInteractions
            .AsNoTracking()
            .Where(i => i.StudentId == studentId && i.Prompt == $"HINT_REQUEST:{exercise.Id}")
            .ToListAsync();
        logged.Should().HaveCount(2, "each consumed hint is logged exactly once in AI_INTERACTIONS");
    }

    [Fact]
    public async Task RequestHint_WhenNoHintsConfigured_Returns503()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var lesson = await CreateCurriculumAsync(db, "NoHints");
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Hintless Exercise",
            Description = "No hints seeded",
            StarterCode = "",
            SolutionCode = "",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        db.Exercises.Add(exercise);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    // ── AI tutor proxy (Task BE-13) ────────────────────────────────────

    [Fact]
    public async Task Tutor_WhenAiServiceUnreachable_ReturnsGracefulMessage_AndLogsInteraction()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());
        var lesson = await CreateCurriculumAsync(db, "Tutor");

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Why does my Python loop never stop?",
            lessonId = lesson.Id
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<TutorResponseDto>(TestJson.Options);
        dto!.Answer.Should().NotBeNullOrWhiteSpace();

        var interaction = await db.AiInteractions
            .AsNoTracking()
            .Where(i => i.StudentId == studentId && i.Prompt == "Why does my Python loop never stop?")
            .SingleOrDefaultAsync();
        interaction.Should().NotBeNull("the tutor exchange must be logged in AI_INTERACTIONS");
        interaction!.LessonId.Should().Be(lesson.Id);
        interaction.Response.Should().Be(dto.Answer);
    }

    [Fact]
    public async Task Tutor_WithEmptyQuery_Returns400()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db, Guid.NewGuid());

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = " " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("title").GetString().Should().Be("INVALID_QUERY");
    }
}
