using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Admin;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Gamification;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Controllers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Phase 2 (growth release) feature tests: timed mock exams, leaderboards, parent portal,
/// content governance and admin moderation.
/// </summary>
public class PhaseDGrowthTests : IClassFixture<TestWebApplicationFactory>, IDisposable
{
    private readonly TestWebApplicationFactory _factory;
    private readonly List<IServiceScope> _scopes = [];

    public PhaseDGrowthTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    public void Dispose()
    {
        foreach (var scope in _scopes)
            scope.Dispose();
    }

    private static async Task<Guid> CreateUserAsync(CodeBacDbContext db, UserRole role, string? email = null)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = email ?? $"{role.ToString().ToLowerInvariant()}_{id:N}@codebac.org",
            Role = role,
            FullName = $"{role} {id:N}",
            CreatedAt = DateTime.UtcNow
        });
        if (role == UserRole.Student)
        {
            db.StudentProfiles.Add(new StudentProfile { StudentId = id, TotalPoints = 0, CreatedAt = DateTime.UtcNow });
        }
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<(Lesson Lesson, MockExam Exam, List<Question> Questions)> CreateExamAsync(
        CodeBacDbContext db, int durationMinutes = 10, int maxAttempts = 3, int questionCount = 4)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "Exam Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Exam Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        var exam = new MockExam
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            Title = "Midterm Mock Exam",
            DurationMinutes = durationMinutes,
            MaxAttempts = maxAttempts,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };
        db.MockExams.Add(exam);

        var questions = new List<Question>();
        for (var i = 0; i < questionCount; i++)
        {
            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                QuestionText = $"Exam question {i}",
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
            db.MockExamQuestions.Add(new MockExamQuestion { ExamId = exam.Id, QuestionId = question.Id, OrderIndex = i });
        }

        await db.SaveChangesAsync();
        return (lesson, exam, questions);
    }

    private static object BuildSubmitBody(IEnumerable<(Guid QuestionId, Guid? SelectedOptionId)> answers) =>
        new MockExamSubmitRequest(answers.Select(a => new MockExamSubmittedAnswerDto(a.QuestionId, a.SelectedOptionId)).ToList());

    private static async Task<Dictionary<Guid, Guid>> GetCorrectOptionsAsync(CodeBacDbContext db, IEnumerable<Guid> questionIds)
    {
        var ids = questionIds.ToList();
        return await db.AnswerOptions
            .Where(o => ids.Contains(o.QuestionId) && o.IsCorrect)
            .ToDictionaryAsync(o => o.QuestionId, o => o.Id);
    }

    // ── Mock exam engine (Task BE-15) ──────────────────────────────────

    [Fact]
    public async Task MockExam_FullFlow_GradesPointsPerCorrectAnswer_OnceAcrossAttempts()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db, UserRole.Student);
        var (_, exam, questions) = await CreateExamAsync(db);
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Attempt 1: answer 3 of 4 correctly.
        var start1 = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        start1.StatusCode.Should().Be(HttpStatusCode.OK);
        var started1 = await start1.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);
        started1!.QuestionCount.Should().Be(4);
        started1.AttemptsRemaining.Should().Be(2);

        var raw = await client.GetStringAsync($"/api/v1/mock-exams/{exam.Id}/attempts/{started1.AttemptId}");
        raw.Should().NotContain("isCorrect", "correctness flags must never reach the client during an exam");

        var correct = await GetCorrectOptionsAsync(db, questions.Select(q => q.Id));
        var submit1 = await client.PostAsJsonAsync(
            $"/api/v1/mock-exams/{exam.Id}/attempts/{started1.AttemptId}/submit",
            BuildSubmitBody(questions.Take(3).Select(q => (q.Id, (Guid?)correct[q.Id]))),
            TestJson.Options);
        submit1.StatusCode.Should().Be(HttpStatusCode.OK);

        var result1 = await submit1.Content.ReadFromJsonAsync<MockExamResultDto>(TestJson.Options);
        result1!.CorrectCount.Should().Be(3);
        result1.Score.Should().Be(3);
        result1.PointsAwarded.Should().Be(15);
        result1.FinalScore.Should().Be(3, "attempt 1 is the best score so far");

        var profileAfterFirst = await db.StudentProfiles.AsNoTracking().SingleAsync(p => p.StudentId == studentId);
        profileAfterFirst.TotalPoints.Should().Be(15);

        // Attempt 2: answer all 4 correctly — only the previously-missed question awards points.
        var start2 = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        start2.StatusCode.Should().Be(HttpStatusCode.OK);
        var started2 = await start2.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        var submit2 = await client.PostAsJsonAsync(
            $"/api/v1/mock-exams/{exam.Id}/attempts/{started2!.AttemptId}/submit",
            BuildSubmitBody(questions.Select(q => (q.Id, (Guid?)correct[q.Id]))),
            TestJson.Options);
        submit2.StatusCode.Should().Be(HttpStatusCode.OK);

        var result2 = await submit2.Content.ReadFromJsonAsync<MockExamResultDto>(TestJson.Options);
        result2!.Score.Should().Be(4);
        result2.PointsAwarded.Should().Be(5, "points are awarded once per (student, question)");
        result2.FinalScore.Should().Be(4, "the exam uses the Highest score policy");

        var profileAfterSecond = await db.StudentProfiles.AsNoTracking().SingleAsync(p => p.StudentId == studentId);
        profileAfterSecond.TotalPoints.Should().Be(20);

        // Resubmission of attempt 2 is rejected.
        var resubmit = await client.PostAsJsonAsync(
            $"/api/v1/mock-exams/{exam.Id}/attempts/{started2.AttemptId}/submit",
            BuildSubmitBody(questions.Select(q => (q.Id, (Guid?)correct[q.Id]))),
            TestJson.Options);
        resubmit.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task MockExam_WhenExpired_SubmitReturns409_AndSealsAttempt()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db, UserRole.Student);
        var (_, exam, _) = await CreateExamAsync(db, durationMinutes: 10);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var stale = new MockExamAttempt
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            ExamId = exam.Id,
            StartedAt = DateTime.UtcNow.AddMinutes(-15), // past 10 min + 1 min grace
            CreatedAt = DateTime.UtcNow.AddMinutes(-15)
        };
        db.MockExamAttempts.Add(stale);
        await db.SaveChangesAsync();

        var response = await client.PostAsJsonAsync(
            $"/api/v1/mock-exams/{exam.Id}/attempts/{stale.Id}/submit", BuildSubmitBody([]), TestJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("title").GetString().Should().Be("ATTEMPT_EXPIRED");

        await db.Entry(stale).ReloadAsync();
        stale.SubmittedAt.Should().NotBeNull();
        stale.Score.Should().Be(0);
    }

    [Fact]
    public async Task MockExam_AttemptLimitEnforced()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db, UserRole.Student);
        var (_, exam, _) = await CreateExamAsync(db, maxAttempts: 2);
        var client = _factory.CreateAuthenticatedClient(studentId);

        for (var i = 0; i < 2; i++)
        {
            db.MockExamAttempts.Add(new MockExamAttempt
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                ExamId = exam.Id,
                StartedAt = DateTime.UtcNow.AddMinutes(-30),
                SubmittedAt = DateTime.UtcNow.AddMinutes(-20),
                CreatedAt = DateTime.UtcNow.AddMinutes(-30)
            });
        }
        await db.SaveChangesAsync();

        var start = await client.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        start.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("title").GetString().Should().Be("ATTEMPT_LIMIT_REACHED");
    }

    [Fact]
    public async Task MockExam_ForeignAttempt_Returns404()
    {
        await using var db = GetDbContext();
        var owner = await CreateUserAsync(db, UserRole.Student);
        var attacker = await CreateUserAsync(db, UserRole.Student);
        var (_, exam, _) = await CreateExamAsync(db);
        var ownerClient = _factory.CreateAuthenticatedClient(owner);
        var attackerClient = _factory.CreateAuthenticatedClient(attacker);

        var start = await ownerClient.PostAsync($"/api/v1/mock-exams/{exam.Id}/start", null);
        var started = await start.Content.ReadFromJsonAsync<MockExamStartDto>(TestJson.Options);

        var response = await attackerClient.PostAsJsonAsync(
            $"/api/v1/mock-exams/{exam.Id}/attempts/{started!.AttemptId}/submit",
            BuildSubmitBody([]), TestJson.Options);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Leaderboards (Task BE-16) ──────────────────────────────────────

    [Fact]
    public async Task Leaderboard_AllTime_RespectsOptIn_AndRanksByPoints()
    {
        await using var db = GetDbContext();
        var championId = await CreateUserAsync(db, UserRole.Student);
        var optedOutId = await CreateUserAsync(db, UserRole.Student);
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());

        var profile1 = await db.StudentProfiles.SingleAsync(p => p.StudentId == championId);
        // Max int so no leftover profile in the shared database can ever outrank it.
        // Earlier runs of this test leave their own champions at int.MaxValue behind; if we
        // did not reset them, the new champion would merely tie and lose the CreatedAt
        // tie-break (rank 2, 3, …), so heal the residue from previous runs first.
        var leftoverChampions = await db.StudentProfiles
            .Where(p => p.TotalPoints == int.MaxValue && p.StudentId != championId)
            .ToListAsync();
        foreach (var leftover in leftoverChampions)
            leftover.TotalPoints = 0;

        profile1.TotalPoints = int.MaxValue;
        var profile2 = await db.StudentProfiles.SingleAsync(p => p.StudentId == optedOutId);
        profile2.TotalPoints = 5000;
        profile2.LeaderboardOptIn = false;

        var badge = new Badge
        {
            Id = Guid.NewGuid(),
            // Unique title so this test never collides with the seeder's "Platinum Master"
            // natural key (the seeder matches badges by title, and these rows persist).
            Title = $"Leaderboard Platinum {Guid.NewGuid():N}",
            Description = "Top tier",
            Level = BadgeLevel.Platinum,
            PointsThreshold = 3000,
            CreatedAt = DateTime.UtcNow
        };
        db.Badges.Add(badge);
        db.StudentBadges.Add(new StudentBadge { StudentId = championId, BadgeId = badge.Id, EarnedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var response = await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var board = await response.Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        board!.Type.Should().Be("alltime");
        board.Entries.Should().NotBeEmpty();

        // Ordering behaviour (robust against leftover rows from earlier runs in the
        // shared database): ranks are 1..n ascending and points never increase with rank.
        board.Entries.Select(e => e.Rank).Should().BeInAscendingOrder();
        board.Entries.Select(e => e.Points).Should().BeInDescendingOrder();
        board.Entries.Select(e => e.Rank).Should().OnlyHaveUniqueItems();
        board.Entries.Should().OnlyContain(e => e.Points >= 0);

        // Our opt-in champion must appear, at the top given int.MaxValue points,
        // with his highest badge attached.
        var championEntry = board.Entries.First(e => e.StudentId == championId);
        championEntry.Rank.Should().Be(1, "int.MaxValue points cannot be outranked");
        championEntry.Points.Should().Be(int.MaxValue);
        championEntry.BadgeLevel.Should().Be("Platinum");

        // Opted-out students are excluded regardless of their points.
        board.Entries.Should().NotContain(e => e.StudentId == optedOutId, "opted-out students are excluded");
    }

    [Fact]
    public async Task Leaderboard_Weekly_CountsOnlyLedgerSinceCairoSaturday()
    {
        await using var db = GetDbContext();
        var inWeekStudent = await CreateUserAsync(db, UserRole.Student);
        var lastWeekStudent = await CreateUserAsync(db, UserRole.Student);
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());

        // Same week-start computation as the controller: most recent Saturday 00:00 Cairo → UTC.
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
        var cairoNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, cairo);
        var daysSinceSaturday = ((int)cairoNow.DayOfWeek + 1) % 7;
        var weekStartUtc = TimeZoneInfo.ConvertTimeToUtc(cairoNow.Date.AddDays(-daysSinceSaturday), cairo);

        db.PointsTransactions.Add(new PointsTransaction
        {
            StudentId = inWeekStudent, Points = 30, Reason = $"wtest:{Guid.NewGuid():N}", CreatedAt = weekStartUtc.AddHours(1)
        });
        db.PointsTransactions.Add(new PointsTransaction
        {
            StudentId = inWeekStudent, Points = 12, Reason = $"wtest:{Guid.NewGuid():N}", CreatedAt = weekStartUtc.AddHours(2)
        });
        db.PointsTransactions.Add(new PointsTransaction
        {
            StudentId = lastWeekStudent, Points = 500, Reason = $"wtest:{Guid.NewGuid():N}", CreatedAt = weekStartUtc.AddDays(-2)
        });
        await db.SaveChangesAsync();

        var response = await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var board = await response.Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        board!.Type.Should().Be("weekly");
        board.WeekStartUtc.Should().Be(weekStartUtc);

        var entry = board.Entries.FirstOrDefault(e => e.StudentId == inWeekStudent);
        entry.Should().NotBeNull();
        entry!.Points.Should().Be(42, "only the two in-week transactions count (30 + 12)");
        board.Entries.Should().NotContain(e => e.StudentId == lastWeekStudent,
            "last week's points reset when the Cairo Saturday boundary passed");
    }

    // ── Gamification ledger & badges ───────────────────────────────────

    [Fact]
    public async Task Gamification_Points_ReturnsOnlyOwnLedger_NewestFirst()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db, UserRole.Student);
        var otherId = await CreateUserAsync(db, UserRole.Student);

        var older = new PointsTransaction
        {
            StudentId = studentId, Points = 10,
            Reason = $"gt:{Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow.AddMinutes(-10)
        };
        var newer = new PointsTransaction
        {
            StudentId = studentId, Points = 25,
            Reason = $"gt:{Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        };
        db.PointsTransactions.Add(older);
        db.PointsTransactions.Add(newer);
        db.PointsTransactions.Add(new PointsTransaction
        {
            StudentId = otherId, Points = 999,
            Reason = $"gt:{Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/gamification/points");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var paged = await response.Content.ReadFromJsonAsync<PagedResult<PointTransactionDto>>(TestJson.Options);
        paged.Should().NotBeNull();
        var ledger = paged!.Items;
        ledger.Should().HaveCount(2);
        ledger.Select(p => p.Id).Should().BeEquivalentTo([older.Id, newer.Id]);
        ledger[0].Id.Should().Be(newer.Id, "newest transactions come first");
        ledger.Should().NotContain(p => p.Points == 999, "another student's ledger must not leak");
    }

    [Fact]
    public async Task Gamification_Badges_SplitEarnedAndLocked()
    {
        await using var db = GetDbContext();
        var studentId = await CreateUserAsync(db, UserRole.Student);

        var profile = await db.StudentProfiles.SingleAsync(p => p.StudentId == studentId);
        profile.TotalPoints = 12345;

        var earned = new Badge
        {
            Id = Guid.NewGuid(),
            Title = $"Earned {Guid.NewGuid():N}",
            Description = "earned badge",
            Level = BadgeLevel.Gold,
            PointsThreshold = 12345,
            CreatedAt = DateTime.UtcNow
        };
        var locked = new Badge
        {
            Id = Guid.NewGuid(),
            Title = $"Locked {Guid.NewGuid():N}",
            Description = "locked badge",
            Level = BadgeLevel.Platinum,
            PointsThreshold = 54321,
            CreatedAt = DateTime.UtcNow
        };
        db.Badges.Add(earned);
        db.Badges.Add(locked);
        db.StudentBadges.Add(new StudentBadge
        {
            StudentId = studentId, BadgeId = earned.Id, EarnedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.GetAsync("/api/v1/gamification/badges");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var board = await response.Content.ReadFromJsonAsync<BadgeProgressDto>(TestJson.Options);
        board.Should().NotBeNull();
        board!.TotalPoints.Should().Be(12345);
        board.Earned.Should().ContainSingle(b => b.BadgeId == earned.Id).Which.EarnedAt.Should().NotBeNull();
        board.Locked.Should().ContainSingle(b => b.BadgeId == locked.Id).Which.EarnedAt.Should().BeNull();
        board.Locked.Should().NotContain(b => b.BadgeId == earned.Id);
        board.Earned.Should().NotContain(b => b.BadgeId == locked.Id);
        board.Locked.Select(b => b.PointsThreshold).Should().BeInAscendingOrder();
    }

    // ── Parent portal (Task BE-17) ─────────────────────────────────────

    [Fact]
    public async Task Parent_GetStudents_ReturnsOnlyLinkedChildren()
    {
        await using var db = GetDbContext();
        var parentId = await CreateUserAsync(db, UserRole.Parent);
        var childA = await CreateUserAsync(db, UserRole.Student);
        var childB = await CreateUserAsync(db, UserRole.Student);
        var stranger = await CreateUserAsync(db, UserRole.Student);

        db.ParentStudentRelationships.Add(new ParentStudentRelationship { ParentId = parentId, StudentId = childA, CreatedAt = DateTime.UtcNow });
        db.ParentStudentRelationships.Add(new ParentStudentRelationship { ParentId = parentId, StudentId = childB, CreatedAt = DateTime.UtcNow });
        db.Streaks.Add(new Streak { StudentId = childA, CurrentStreak = 3, LongestStreak = 5, LastLoginDate = DateOnly.FromDateTime(DateTime.UtcNow), CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(parentId, role: "parent");
        var response = await client.GetAsync("/api/v1/parent/students");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var students = await response.Content.ReadFromJsonAsync<List<ParentStudentDto>>(TestJson.Options);
        students!.Should().HaveCount(2);
        students.Select(s => s.StudentId).Should().BeEquivalentTo([childA, childB]);
        students.Single(s => s.StudentId == childA).CurrentStreak.Should().Be(3);
        students.Should().NotContain(s => s.StudentId == stranger);
    }

    [Fact]
    public async Task Parent_Progress_ReturnsSummary_WhenLinked_And404_WhenNot()
    {
        await using var db = GetDbContext();
        var parentId = await CreateUserAsync(db, UserRole.Parent);
        var child = await CreateUserAsync(db, UserRole.Student);
        var stranger = await CreateUserAsync(db, UserRole.Student);
        db.ParentStudentRelationships.Add(new ParentStudentRelationship { ParentId = parentId, StudentId = child, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(parentId, role: "parent");

        var linked = await client.GetAsync($"/api/v1/parent/students/{child}/progress");
        linked.StatusCode.Should().Be(HttpStatusCode.OK);
        var progress = await linked.Content.ReadFromJsonAsync<ParentStudentProgressDto>(TestJson.Options);
        progress!.StudentId.Should().Be(child);
        progress.WeakTopics.Should().NotBeNull();

        var unlinked = await client.GetAsync($"/api/v1/parent/students/{stranger}/progress");
        unlinked.StatusCode.Should().Be(HttpStatusCode.NotFound, "unlinked students must not be enumerable");

        // A student calling parent endpoints is rejected by role authorization.
        var studentClient = _factory.CreateAuthenticatedClient(child);
        var forbidden = await studentClient.GetAsync($"/api/v1/parent/students/{child}/progress");
        forbidden.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized);
    }

    // ── Content governance (Task BE-18) ────────────────────────────────

    private async Task<(Guid ReviewerId, HttpClient Client)> CreateReviewerAsync()
    {
        await using var db = GetDbContext();
        var reviewerId = await CreateUserAsync(db, UserRole.Student);
        return (reviewerId, _factory.CreateAuthenticatedClient(reviewerId, role: "reviewer"));
    }

    [Fact]
    public async Task Review_Approve_AppliesSnapshot_RecordsReviewAndAudit()
    {
        await using var db = GetDbContext();
        var (reviewerId, client) = await CreateReviewerAsync();
        var authorId = await CreateUserAsync(db, UserRole.Student);

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = "Gov Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "Gov Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "Old Title", Content = "Old content", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        var revision = new ContentRevision
        {
            EntityType = "lesson",
            EntityId = lesson.Id,
            ContentSnapshot = JsonSerializer.Serialize(new { content = "Updated content v2", titleEn = "New Title" }),
            AuthorId = authorId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(revision);
        await db.SaveChangesAsync();

        var approve = await client.PostAsJsonAsync($"/api/v1/review/revisions/{revision.Id}/approve", new { comments = "Looks good" });
        approve.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var updatedLesson = await db.Lessons.AsNoTracking().SingleAsync(l => l.Id == lesson.Id);
        updatedLesson.Content.Should().Be("Updated content v2");
        updatedLesson.TitleEn.Should().Be("New Title");

        var approvedRevision = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revision.Id);
        approvedRevision.Status.Should().Be(RevisionStatus.Approved);

        var review = await db.Set<ContentReview>().AsNoTracking().SingleAsync(r => r.RevisionId == revision.Id);
        review.Decision.Should().Be(ReviewDecision.Approved);
        review.ReviewerId.Should().Be(reviewerId);

        var audit = await db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "REVISION_APPROVED" && a.Details!.Contains(revision.Id.ToString()));
        audit.UserId.Should().Be(reviewerId);
    }

    [Fact]
    public async Task Review_Reject_RequiresComments_AndRecordsDecision()
    {
        await using var db = GetDbContext();
        var (_, client) = await CreateReviewerAsync();
        var authorId = await CreateUserAsync(db, UserRole.Student);

        var revision = new ContentRevision
        {
            EntityType = "question",
            EntityId = Guid.NewGuid(),
            ContentSnapshot = "{\"questionText\":\"draft\"}",
            AuthorId = authorId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(revision);
        await db.SaveChangesAsync();

        var missingComments = await client.PostAsJsonAsync($"/api/v1/review/revisions/{revision.Id}/reject", new { comments = " " });
        missingComments.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var reject = await client.PostAsJsonAsync($"/api/v1/review/revisions/{revision.Id}/reject", new { comments = "Wrong difficulty mix" });
        reject.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var rejected = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revision.Id);
        rejected.Status.Should().Be(RevisionStatus.Rejected);

        var review = await db.Set<ContentReview>().AsNoTracking().SingleAsync(r => r.RevisionId == revision.Id);
        review.Decision.Should().Be(ReviewDecision.Rejected);
        review.Comments.Should().Be("Wrong difficulty mix");
    }

    [Fact]
    public async Task Review_ApproveNonPendingRevision_Returns409()
    {
        await using var db = GetDbContext();
        var (_, client) = await CreateReviewerAsync();
        var authorId = await CreateUserAsync(db, UserRole.Student);

        var revision = new ContentRevision
        {
            EntityType = "lesson",
            EntityId = Guid.NewGuid(),
            ContentSnapshot = "{}",
            AuthorId = authorId,
            Status = RevisionStatus.Rejected,
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(revision);
        await db.SaveChangesAsync();

        var response = await client.PostAsJsonAsync($"/api/v1/review/revisions/{revision.Id}/approve", new { comments = "" });
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("title").GetString().Should().Be("REVISION_NOT_PENDING");
    }

    // ── Admin moderation ───────────────────────────────────────────────

    private async Task<(Guid AdminId, HttpClient Client)> CreateAdminAsync()
    {
        await using var db = GetDbContext();
        var adminId = await CreateUserAsync(db, UserRole.Student);
        return (adminId, _factory.CreateAuthenticatedClient(adminId, role: "admin"));
    }

    [Fact]
    public async Task Admin_UserListing_Suspension_AndPostDeletion()
    {
        await using var db = GetDbContext();
        var (_, adminClient) = await CreateAdminAsync();
        var targetId = await CreateUserAsync(db, UserRole.Student);

        // Listing + search (target's email embeds its unique id, so search matches exactly one user).
        var listing = await adminClient.GetAsync($"/api/v1/admin/users?pageSize=50&search={targetId:N}");
        listing.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await listing.Content.ReadFromJsonAsync<PagedResult<AdminUserDto>>(TestJson.Options);
        page!.Items.Should().Contain(u => u.UserId == targetId);

        // Suspension.
        var suspend = await adminClient.PatchAsJsonAsync($"/api/v1/admin/users/{targetId}/status", new { isActive = false });
        suspend.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var suspended = await db.Users.AsNoTracking().SingleAsync(u => u.Id == targetId);
        suspended.IsActive.Should().BeFalse();

        // Community post hard delete cascades answers.
        var post = new CommunityPost { Id = Guid.NewGuid(), UserId = targetId, Title = "Bad post", Content = "…", CreatedAt = DateTime.UtcNow };
        db.CommunityPosts.Add(post);
        db.CommunityAnswers.Add(new CommunityAnswer { Id = Guid.NewGuid(), PostId = post.Id, UserId = targetId, Content = "answer", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var delete = await adminClient.DeleteAsync($"/api/v1/admin/community/posts/{post.Id}");
        delete.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await db.CommunityPosts.AsNoTracking().CountAsync(p => p.Id == post.Id)).Should().Be(0);
        (await db.CommunityAnswers.AsNoTracking().CountAsync(a => a.PostId == post.Id)).Should().Be(0, "answers cascade with the post");
    }

    [Fact]
    public async Task Admin_GenerateQuestions_WhenAiOffline_CreatesZeroRevisions_ButValidatesLesson()
    {
        await using var db = GetDbContext();
        var (_, adminClient) = await CreateAdminAsync();

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = "AI Subject", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "AI Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "AI Lesson", Content = "Python fundamentals cover variables, input conversion, conditions, loops, and basic output formatting.", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        // No AI service configured in the test host → graceful empty result.
        var response = await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-questions", new
        {
            lessonId = lesson.Id,
            count = 3
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<GeneratedQuestionsResponse>(TestJson.Options);
        result!.RevisionsCreated.Should().Be(0);
        result.RevisionIds.Should().BeEmpty();

        // Unknown lesson → 404.
        var missing = await adminClient.PostAsJsonAsync("/api/v1/admin/ai/generate-questions", new
        {
            lessonId = Guid.NewGuid(),
            count = 3
        });
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
