using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Boundary tests for DB-backed calculators covered under G3:
/// weak-topic error-rate thresholds and milestone badge point thresholds.
/// </summary>
public class CoreRulesCoverageTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CoreRulesCoverageTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BadgeThreshold_AwardsOnlyAtOrAboveExactThreshold_WithoutDuplicates()
    {
        var studentId = Guid.NewGuid();
        const int threshold = 100_000;
        Guid badgeId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var points = scope.ServiceProvider.GetRequiredService<IPointsService>();

            // Keep the threshold badge strictly inside an uncommitted transaction so concurrent
            // tests (e.g., GamificationMeTests.NextThreshold) never observe it and zero residue remains.
            await using var tx = await db.Database.BeginTransactionAsync();

            db.Users.Add(new User
            {
                Id = studentId,
                Email = $"g3_badge_{studentId:N}@codebac.test",
                FullName = "G3 Badge Student",
                Role = UserRole.Student,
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
            badgeId = Guid.NewGuid();
            db.Badges.Add(new Badge
            {
                Id = badgeId,
                Title = $"G3 Threshold Badge {badgeId:N}",
                Description = "Exact boundary badge",
                Level = BadgeLevel.Gold,
                PointsThreshold = threshold,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            // 1 point below threshold -> badge MUST NOT be granted.
            await points.AwardOnceAsync(studentId, threshold - 1, $"g3_below:{studentId:N}", DateTime.UtcNow);
            (await db.StudentBadges.AsNoTracking()
                    .AnyAsync(sb => sb.StudentId == studentId && sb.BadgeId == badgeId))
                .Should().BeFalse("threshold - 1 must not unlock the badge");

            // +1 point reaches exact threshold -> badge MUST be granted.
            await points.AwardOnceAsync(studentId, 1, $"g3_exact:{studentId:N}", DateTime.UtcNow);
            (await db.StudentBadges.AsNoTracking()
                    .CountAsync(sb => sb.StudentId == studentId && sb.BadgeId == badgeId))
                .Should().Be(1, "reaching exact threshold must unlock the badge");

            // Subsequent awards above threshold must not duplicate the badge row.
            await points.AwardOnceAsync(studentId, 50, $"g3_above:{studentId:N}", DateTime.UtcNow);
            (await db.StudentBadges.AsNoTracking()
                    .CountAsync(sb => sb.StudentId == studentId && sb.BadgeId == badgeId))
                .Should().Be(1, "badge grants must remain idempotent");
        }
    }

    [Fact]
    public async Task WeakTopicThreshold_EnforcesExactSampleSizeAndErrorRateBoundaries()
    {
        var studentId = Guid.NewGuid();
        Guid lessonBelowSampleId;
        Guid lessonBelowRateId;
        Guid lessonAtBoundaryId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var weakTopics = scope.ServiceProvider.GetRequiredService<IWeakTopicService>();

            // Roll back on dispose so seeded quiz fixtures leave zero DB residue.
            await using var tx = await db.Database.BeginTransactionAsync();

            db.Users.Add(new User
            {
                Id = studentId,
                Email = $"g3_wt_{studentId:N}@codebac.test",
                FullName = "G3 WeakTopic Student",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });

            var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"G3 WT Subj {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
            var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "G3 WT Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var lessonBelowSample = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس 1", TitleEn = "G3 Below Sample", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var lessonBelowRate = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس 2", TitleEn = "G3 Below Rate", OrderIndex = 2, CreatedAt = DateTime.UtcNow };
            var lessonAtBoundary = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس 3", TitleEn = "G3 At Boundary", OrderIndex = 3, CreatedAt = DateTime.UtcNow };

            lessonBelowSampleId = lessonBelowSample.Id;
            lessonBelowRateId = lessonBelowRate.Id;
            lessonAtBoundaryId = lessonAtBoundary.Id;

            db.Subjects.Add(subject);
            db.Units.Add(unit);
            db.Lessons.AddRange(lessonBelowSample, lessonBelowRate, lessonAtBoundary);

            // 4/4 wrong (100% error rate, but below MinimumSampleSize = 5) -> excluded.
            SeedSubmittedQuizAnswers(db, studentId, lessonBelowSampleId, [false, false, false, false]);
            // 1/5 wrong (20% error rate < 40%) -> excluded.
            SeedSubmittedQuizAnswers(db, studentId, lessonBelowRateId, [false, true, true, true, true]);
            // 2/5 wrong (exact 40% error rate at MinimumSampleSize = 5) -> included.
            SeedSubmittedQuizAnswers(db, studentId, lessonAtBoundaryId, [false, false, true, true, true]);

            await db.SaveChangesAsync();

            var result = await weakTopics.GetWeakTopicsAsync(studentId);
            result.Select(w => w.LessonId).Should().Equal(lessonAtBoundaryId);
            result[0].AnsweredQuestions.Should().Be(5);
            result[0].IncorrectAnswers.Should().Be(2);
            result[0].ErrorRate.Should().Be(0.40m);
        }
    }

    private static void SeedSubmittedQuizAnswers(
        CodeBacDbContext db,
        Guid studentId,
        Guid lessonId,
        IReadOnlyList<bool> correctnessFlags)
    {
        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            Title = $"G3 Quiz {Guid.NewGuid():N}",
            MaxAttempts = 3,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        var attempt = new QuizAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            QuizId = quiz.Id,
            AttemptNumber = 1,
            Status = QuizAttemptStatus.Submitted,
            StartedAt = DateTime.UtcNow,
            SubmittedAt = DateTime.UtcNow
        };
        db.Quizzes.Add(quiz);
        db.QuizAttempts.Add(attempt);

        for (var i = 0; i < correctnessFlags.Count; i++)
        {
            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lessonId,
                QuestionText = $"Q{i}",
                QuestionType = "MultipleChoice",
                Difficulty = "Easy",
                CreatedAt = DateTime.UtcNow
            };
            var opt = new AnswerOption
            {
                Id = Guid.NewGuid(),
                QuestionId = question.Id,
                OptionText = "A",
                IsCorrect = true,
                CreatedAt = DateTime.UtcNow
            };
            db.Questions.Add(question);
            db.AnswerOptions.Add(opt);
            db.QuizAnswers.Add(new QuizAnswer
            {
                Id = Guid.NewGuid(),
                AttemptId = attempt.Id,
                QuestionId = question.Id,
                SelectedOptionId = opt.Id,
                IsCorrect = correctnessFlags[i],
                CreatedAt = DateTime.UtcNow
            });
        }
    }
}
