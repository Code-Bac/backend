using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Concurrency race suite (Execution Plan 6.2 / G2): verifies attempt quotas, quiz retries and
/// double submits, hint caps, idempotency keys, lesson completion points, admin/reviewer double
/// approval, soft-delete/restore audits, and refresh-token reuse revocation under concurrent load.
/// </summary>
public class ConcurrencyRaceTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ConcurrencyRaceTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private static async Task<Guid> CreateStudentAsync(CodeBacDbContext db)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"race_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Race Student {studentId:N}",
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

    private static async Task<(Lesson Lesson, Exercise Exercise)> CreateLessonWithExerciseAsync(
        CodeBacDbContext db, bool withExercise)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة اختبار التزامن",
            TitleEn = $"Race Subject {suffix}",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة اختبار التزامن",
            TitleEn = $"Race Unit {suffix}",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس اختبار التزامن",
            TitleEn = $"Race Lesson {suffix}",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        Exercise exercise;
        if (withExercise)
        {
            exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "Race Exercise",
                Description = "Read two integers and print their sum.",
                StarterCode = "a = int(input())\nb = int(input())\n",
                SolutionCode = "a = int(input())\nb = int(input())\nprint(a + b)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(exercise);

            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "3\n5\n",
                ExpectedOutput = "8",
                IsHidden = false,
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });
            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = "10\n20\n",
                ExpectedOutput = "30",
                IsHidden = true,
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            });
        }
        else
        {
            // The no-exercise lesson is completed through PATCH /progress; the exercise
            // value is unused by the dedicated race test but keeps the helper uniform.
            exercise = null!;
        }

        await db.SaveChangesAsync();
        return (lesson, exercise);
    }

    [Fact]
    public async Task ParallelExerciseSubmissions_ConsumeExactlyFiveAttempts_WithUniqueNumbers()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, exercise) = await CreateLessonWithExerciseAsync(db, withExercise: true);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var request = new SubmitExerciseRequest(
            Code: "a = int(input())\nb = int(input())\nprint(a + b)");

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            client.PostAsJsonAsync($"/api/v1/exercises/{exercise.Id}/submit", request)));

        var accepted = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        accepted.Should().Be(5, "the advisory-locked lease stage must admit at most five attempts");

        var rejected = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);
        rejected.Should().Be(5, "the remaining submissions must be rejected with 409");

        await using var verifyDb = GetDbContext();
        var attempts = await verifyDb.ExerciseSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId
                        && s.ExerciseId == exercise.Id
                        && s.AttemptNumber != null)
            .Select(s => s.AttemptNumber!.Value)
            .ToListAsync();

        attempts.Should().HaveCount(5, "exactly five attempts may be consumed");
        attempts.Should().OnlyHaveUniqueItems("concurrency must not duplicate attempt numbers");
        attempts.OrderBy(n => n).Should().Equal(1, 2, 3, 4, 5);
    }

    [Fact]
    public async Task ParallelLessonCompletions_AwardTenPointsExactlyOnce()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (lesson, _) = await CreateLessonWithExerciseAsync(db, withExercise: false);

        // Pre-create the progress row so this test isolates the ledger dedup from the
        // separate (unique-index protected) progress-row insert.
        db.Progresses.Add(new Progress
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            LessonId = lesson.Id,
            Status = ProgressStatus.InProgress,
            CompletionPercentage = 0m,
            LastAccessedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            client.PatchAsJsonAsync(
                $"/api/v1/lessons/{lesson.Id}/progress",
                new { status = "Completed" })));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

        var awarded = 0;
        foreach (var response in responses)
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            awarded += body.RootElement.GetProperty("pointsAwarded").GetInt32();
        }
        awarded.Should().Be(10, "the lesson bonus must be awarded exactly once across ten races");

        await using var verifyDb = GetDbContext();

        var ledgerRows = await verifyDb.PointsTransactions
            .AsNoTracking()
            .CountAsync(p => p.StudentId == studentId && p.Reason == $"lesson:{lesson.Id}");
        ledgerRows.Should().Be(1, "UNIQUE (student_id, reason) must collapse concurrent inserts");

        var profile = await verifyDb.StudentProfiles
            .AsNoTracking()
            .FirstAsync(p => p.StudentId == studentId);
        profile.TotalPoints.Should().Be(10, "the profile balance must not double-count the bonus");
    }

    [Fact]
    public async Task ConcurrentApproval_ProducesOneWinnerAndZeroDuplicateEntities()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "race_app");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "race_app");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var token = $"raceapp_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/quiz",
            ContentTypeTestMatrix.BuildCreatePayload("quiz", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            using var client = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
            return await client.PostAsJsonAsync(
                $"/api/v1/review/revisions/{rev!.RevisionId}/approve",
                new { comments = $"Race {i}" });
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.NoContent).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(5);

        using var verifyDb = GetDbContext();
        (await verifyDb.Quizzes.AsNoTracking().CountAsync(q => q.LessonId == prereqs.LessonId && q.Title == $"Quiz {token}"))
            .Should().Be(1);
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == rev!.RevisionId))
            .Should().Be(1);
        (await verifyDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == rev!.RevisionId))
            .Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentSoftDelete_AndRestore_WriteSingleAuditRowEach()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "race_del");
            var prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
            lessonId = prereqs.LessonId;
        }

        var deleteResponses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(adminId, "admin");
            return await client.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        }));

        deleteResponses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NoContent);

        var restoreResponses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(adminId, "admin");
            return await client.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null);
        }));

        restoreResponses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NoContent);

        await using var verifyDb = GetDbContext();
        (await verifyDb.AuditLogs.AsNoTracking()
                .CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_SOFT_DELETED" && a.Details!.Contains(lessonId.ToString())))
            .Should().Be(1, "advisory lock must ensure concurrent soft deletes emit at most one audit entry");
        (await verifyDb.AuditLogs.AsNoTracking()
                .CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_RESTORED" && a.Details!.Contains(lessonId.ToString())))
            .Should().Be(1, "advisory lock must ensure concurrent restores emit at most one audit entry");
    }

    private static async Task<(Guid QuizId, Guid QuestionId, Guid CorrectOptionId)> CreateQuizWithQuestionAsync(
        CodeBacDbContext db, int maxAttempts = 3)
    {
        var (lesson, _) = await CreateLessonWithExerciseAsync(db, withExercise: false);
        var question = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = "Race Quiz Question?",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = DateTime.UtcNow
        };
        var correctOption = new AnswerOption
        {
            Id = Guid.NewGuid(),
            QuestionId = question.Id,
            OptionText = "Correct",
            IsCorrect = true,
            CreatedAt = DateTime.UtcNow
        };
        var wrongOption = new AnswerOption
        {
            Id = Guid.NewGuid(),
            QuestionId = question.Id,
            OptionText = "Wrong",
            IsCorrect = false,
            CreatedAt = DateTime.UtcNow
        };
        question.Options.Add(correctOption);
        question.Options.Add(wrongOption);

        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = $"Race Quiz {Guid.NewGuid():N}",
            MaxAttempts = maxAttempts,
            ScorePolicy = "Highest",
            CreatedAt = DateTime.UtcNow
        };

        db.Questions.Add(question);
        db.Quizzes.Add(quiz);
        db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = question.Id, OrderIndex = 1 });
        await db.SaveChangesAsync();
        return (quiz.Id, question.Id, correctOption.Id);
    }

    [Fact]
    public async Task ParallelQuizStarts_CreateSingleActiveAttempt_WithAttemptNumberOne()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (quizId, _, _) = await CreateQuizWithQuestionAsync(db, maxAttempts: 3);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(studentId);
            return await client.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1,
            "only one concurrent quiz start may create the active attempt");
        var conflicts = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        conflicts.Should().HaveCount(5);
        foreach (var conflict in conflicts)
        {
            using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ActiveAttemptExists);
        }

        await using var verifyDb = GetDbContext();
        var attempts = await verifyDb.QuizAttempts
            .AsNoTracking()
            .Where(a => a.StudentId == studentId && a.QuizId == quizId)
            .ToListAsync();

        attempts.Should().ContainSingle();
        attempts[0].AttemptNumber.Should().Be(1);
        (await verifyDb.QuizAnswers.AsNoTracking().CountAsync(a => a.AttemptId == attempts[0].Id))
            .Should().Be(1, "no orphan placeholder answer rows may be created");
    }

    [Fact]
    public async Task ParallelQuizRetry_CreatesSingleAttemptTwo_AndRejectsPastMaxAttempts()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (quizId, questionId, correctOptionId) = await CreateQuizWithQuestionAsync(db, maxAttempts: 2);

        using var client = _factory.CreateAuthenticatedClient(studentId);
        var start1 = await client.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        start1.StatusCode.Should().Be(HttpStatusCode.OK);
        var attempt1 = await start1.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var submit1 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quizId}/attempts/{attempt1!.AttemptId}/submit",
            new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]));
        submit1.StatusCode.Should().Be(HttpStatusCode.OK);

        // Race 6 retry requests after attempt 1 -> exactly 1 creates attempt #2, 5 get ACTIVE_ATTEMPT_EXISTS.
        var retryResponses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var raceClient = _factory.CreateAuthenticatedClient(studentId);
            return await raceClient.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        }));

        retryResponses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        var retryConflicts = retryResponses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        retryConflicts.Should().HaveCount(5);
        foreach (var conflict in retryConflicts)
        {
            using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ActiveAttemptExists);
        }

        var attempt2 = await retryResponses.Single(r => r.StatusCode == HttpStatusCode.OK)
            .Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        attempt2!.AttemptNumber.Should().Be(2);

        var submit2 = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quizId}/attempts/{attempt2.AttemptId}/submit",
            new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]));
        submit2.StatusCode.Should().Be(HttpStatusCode.OK);

        // Race 6 retry requests at MaxAttempts (2/2 consumed) -> all 6 must return 409 ATTEMPT_LIMIT_REACHED.
        var limitResponses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var raceClient = _factory.CreateAuthenticatedClient(studentId);
            return await raceClient.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        }));

        limitResponses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Conflict);
        foreach (var conflict in limitResponses)
        {
            using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AttemptLimitReached);
        }

        await using var verifyDb = GetDbContext();
        var attempts = await verifyDb.QuizAttempts
            .AsNoTracking()
            .Where(a => a.StudentId == studentId && a.QuizId == quizId)
            .ToListAsync();
        attempts.Should().HaveCount(2);
        attempts.Select(a => a.AttemptNumber).OrderBy(n => n).Should().Equal(1, 2);
        (await verifyDb.QuizAnswers.AsNoTracking()
                .CountAsync(a => a.AttemptId == attempt1.AttemptId || a.AttemptId == attempt2.AttemptId))
            .Should().Be(2);
    }

    [Fact]
    public async Task ParallelQuizDoubleSubmit_ScoresAndAwardsPointsExactlyOnce()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (quizId, questionId, correctOptionId) = await CreateQuizWithQuestionAsync(db, maxAttempts: 3);

        using var starter = _factory.CreateAuthenticatedClient(studentId);
        var startResp = await starter.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);

        var submitPayload = new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(studentId);
            return await client.PostAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{started!.AttemptId}/submit",
                submitPayload);
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1,
            "only one concurrent submit may finalize a quiz attempt");
        var conflicts = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        conflicts.Should().HaveCount(5);
        foreach (var conflict in conflicts)
        {
            using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AttemptAlreadySubmitted);
        }

        var winnerBody = await responses.Single(r => r.StatusCode == HttpStatusCode.OK)
            .Content.ReadFromJsonAsync<QuizSubmissionResultDto>(TestJson.Options);
        winnerBody!.PointsAwarded.Should().BeGreaterThan(0);

        await using var verifyDb = GetDbContext();
        var persistedAttempt = await verifyDb.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == started!.AttemptId);
        persistedAttempt.Status.Should().Be(QuizAttemptStatus.Submitted);
        persistedAttempt.SubmittedAt.Should().NotBeNull();

        var allStudentLedgerRows = await verifyDb.PointsTransactions
            .AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .ToListAsync();
        allStudentLedgerRows.Should().ContainSingle("concurrent double submit must insert exactly one points row");
        allStudentLedgerRows[0].Reason.Should().Be(PointsConstants.QuizQuestionReason(quizId, questionId));

        var profile = await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(p => p.StudentId == studentId);
        profile.TotalPoints.Should().Be(winnerBody.PointsAwarded);
    }

    [Fact]
    public async Task ParallelHintRequests_RespectHintCap_AndProduceZeroPartialRows()
    {
        using var offlineFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = ""
                });
            });
        });

        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (_, exercise) = await CreateLessonWithExerciseAsync(db, withExercise: true);

        for (var i = 1; i <= StudentHintConsumption.MaxHints; i++)
        {
            db.Hints.Add(new Hint
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                HintNumber = i,
                Content = $"Race fallback hint #{i}",
                CreatedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var client = offlineFactory.CreateClient();
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(TestAuthHandler.SchemeName);
            client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
            client.DefaultRequestHeaders.Add("X-Test-Role", "student");
            return await client.PostAsync($"/api/v1/exercises/{exercise.Id}/hints", null);
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(StudentHintConsumption.MaxHints,
            "advisory lock must cap concurrent hint requests at MaxHints");
        var conflicts = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        conflicts.Should().HaveCount(8 - StudentHintConsumption.MaxHints);
        foreach (var conflict in conflicts)
        {
            using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.HintLimitReached);
        }

        await using var verifyDb = GetDbContext();
        var rows = await verifyDb.StudentHintConsumptions
            .AsNoTracking()
            .Where(h => h.StudentId == studentId && h.ExerciseId == exercise.Id)
            .ToListAsync();

        rows.Should().HaveCount(StudentHintConsumption.MaxHints);
        rows.Select(r => r.HintNumber).OrderBy(n => n).Should().Equal(Enumerable.Range(1, StudentHintConsumption.MaxHints));
        rows.Should().OnlyContain(r => r.Status == HintConsumptionStatus.Consumed,
            "no pending/partial hint rows may remain after concurrent requests settle");
        (await verifyDb.AiInteractions.AsNoTracking()
                .CountAsync(i => i.StudentId == studentId))
            .Should().Be(StudentHintConsumption.MaxHints, "exactly one interaction log row per consumed hint");
    }

    [Fact]
    public async Task ParallelIdempotentRequests_ExecuteSingleSideEffect_AndReturnConsistentResponse()
    {
        await using var db = GetDbContext();
        var studentId = await CreateStudentAsync(db);
        var (lesson, _) = await CreateLessonWithExerciseAsync(db, withExercise: false);

        var idempotencyKey = $"race-idem-{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var client = _factory.CreateAuthenticatedClient(studentId);
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/lessons/{lesson.Id}/progress")
            {
                Content = JsonContent.Create(new { status = "Completed" })
            };
            req.Headers.Add("Idempotency-Key", idempotencyKey);
            return await client.SendAsync(req);
        }));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));
        bodies.Distinct(StringComparer.Ordinal).Should().ContainSingle(
            "every concurrent replay of the same Idempotency-Key must return the exact same response body");

        using (var doc = JsonDocument.Parse(bodies[0]))
        {
            doc.RootElement.GetProperty("pointsAwarded").GetInt32().Should().Be(10);
        }

        await using var verifyDb = GetDbContext();
        var scopeName = $"u:{studentId}:PATCH:lesson-progress:{studentId}:{lesson.Id}";
        (await verifyDb.IdempotencyRecords.AsNoTracking()
                .CountAsync(r => r.Scope == scopeName && r.Key == idempotencyKey))
            .Should().Be(1, "only one IdempotencyRecord must be stored");
        (await verifyDb.PointsTransactions.AsNoTracking()
                .CountAsync(p => p.StudentId == studentId && p.Reason == $"lesson:{lesson.Id}"))
            .Should().Be(1, "side effect must execute once");
        var progressRows = await verifyDb.Progresses.AsNoTracking()
            .Where(p => p.StudentId == studentId && p.LessonId == lesson.Id)
            .ToListAsync();
        progressRows.Should().ContainSingle();
        progressRows[0].Status.Should().Be(ProgressStatus.Completed);
        (await verifyDb.StudentProfiles.AsNoTracking().FirstAsync(p => p.StudentId == studentId))
            .TotalPoints.Should().Be(10);
    }

    [Fact]
    public async Task ParallelRefreshTokenReuse_RevokesEntireTokenFamily()
    {
        var unique = Guid.NewGuid().ToString("N");
        var email = $"race_ref_{unique}@codebac.org";
        const string password = "RaceRefresh!123";
        Guid userId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var appUser = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                FullName = "Race Refresh User",
                EmailConfirmed = true
            };
            (await userManager.CreateAsync(appUser, password)).Succeeded.Should().BeTrue();
            await userManager.AddToRoleAsync(appUser, "Student");
            userId = appUser.Id;
            db.Users.Add(new User
            {
                Id = userId,
                Email = email,
                FullName = "Race Refresh User",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
            db.StudentProfiles.Add(new StudentProfile { StudentId = userId, TotalPoints = 0, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        using var loginClient = _factory.CreateClient();
        var loginResp = await loginClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var setCookie = loginResp.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.OrdinalIgnoreCase));
        var refreshCookiePair = setCookie.Split(';', 2)[0];

        Guid familyId;
        await using (var verifyDb = GetDbContext())
        {
            familyId = await verifyDb.RefreshTokens
                .AsNoTracking()
                .Where(t => t.UserId == userId)
                .Select(t => t.FamilyId)
                .SingleAsync();
        }

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var client = _factory.CreateClient();
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
            req.Headers.Add("Cookie", refreshCookiePair);
            return await client.SendAsync(req);
        }));

        var okResponses = responses.Where(r => r.StatusCode == HttpStatusCode.OK).ToList();
        okResponses.Count.Should().Be(1, "atomic claim must allow exactly one concurrent refresh rotation");
        responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized).Should().Be(4,
            "all concurrent replays must fail with 401 and trip family revocation");

        // The rotated token from the single winning response must also be revoked by reuse detection.
        var rotatedCookiePair = okResponses[0].Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.OrdinalIgnoreCase))
            .Split(';', 2)[0];
        using (var postRevokeClient = _factory.CreateClient())
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh"))
        {
            req.Headers.Add("Cookie", rotatedCookiePair);
            (await postRevokeClient.SendAsync(req)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        await using (var verifyDb = GetDbContext())
        {
            var activeInFamily = await verifyDb.RefreshTokens
                .AsNoTracking()
                .CountAsync(t => t.FamilyId == familyId && !t.IsRevoked);
            activeInFamily.Should().Be(0, "refresh token reuse must revoke every token in the family");
            (await verifyDb.RefreshTokens.AsNoTracking().CountAsync(t => t.FamilyId == familyId))
                .Should().Be(2, "exactly the original token and one rotated token should exist in the family");
        }
    }
}
