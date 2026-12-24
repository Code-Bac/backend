using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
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
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodeBac.IntegrationTests;

public class ReliabilityTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ReliabilityTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task InjectedFailure_RollsBackAll()
    {
        // 1. Quiz submission: fail on STUDENT_PROFILES update -> QUIZ_ATTEMPTS, QUIZ_ANSWERS, POINTS_TRANSACTIONS all roll back
        await VerifyQuizSubmitRollbackAsync();

        // 2. Exercise submission: fail on PROGRESS insert -> EXERCISE_SUBMISSIONS, POINTS_TRANSACTIONS, STUDENT_PROFILES all roll back
        await VerifyExerciseSubmitRollbackAsync();

        // 3. Review approval: fail on CONTENT_REINDEX_QUEUE insert -> LESSONS, CONTENT_REVISIONS, CONTENT_REVIEWS, AUDIT_LOGS all roll back
        await VerifyReviewApproveRollbackAsync();

        // 4. Account deletion: fail on COMMUNITY_POSTS delete -> USERS, REFRESH_TOKENS, PARENT_LINKING_CODES all roll back
        await VerifyAccountDeletionRollbackAsync();
    }

    [Fact]
    public async Task ConcurrentOperations_PreserveInvariants()
    {
        // 1. Concurrent quiz submit race -> 1 winner, 5 conflicts, exact ledger/profile invariant
        await VerifyConcurrentQuizSubmitAsync();

        // 2. Concurrent exercise completions in the same lesson -> single lesson bonus, exact ledger/profile invariant
        await VerifyConcurrentLessonExercisesAsync();

        // 3. Concurrent MarkBestAnswer on two different answers of one post -> strictly 1 best answer
        await VerifyConcurrentMarkBestAnswerAsync();

        // 4. AcquireAdvisoryLockAsync fails fast outside an active transaction and succeeds inside one
        await using var lockScope = _factory.Services.CreateAsyncScope();
        var lockDb = lockScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        Func<Task> outsideTx = () => lockDb.AcquireAdvisoryLockAsync("f4-test-lock");
        await outsideTx.Should().ThrowAsync<InvalidOperationException>();
        await using (var tx = await lockDb.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted))
        {
            await lockDb.AcquireAdvisoryLockAsync("f4-test-lock");
            await tx.CommitAsync();
        }
    }

    private async Task VerifyQuizSubmitRollbackAsync()
    {
        var interceptor = new TargetedSqlFailureInterceptor("UPDATE \"STUDENT_PROFILES\"");
        await using var app = CreateAppWithInterceptor(interceptor);

        Guid studentId;
        Guid quizId;
        Guid attemptId;
        Guid questionId;
        Guid correctOptionId;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, _, lesson) = await SeedCurriculumAsync(db);

            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                QuestionText = "F4 Quiz Q1",
                QuestionType = "MultipleChoice",
                Difficulty = "Easy",
                CreatedAt = DateTime.UtcNow
            };
            var correctOpt = new AnswerOption { Id = Guid.NewGuid(), QuestionId = question.Id, OptionText = "Right", IsCorrect = true, CreatedAt = DateTime.UtcNow };
            var wrongOpt = new AnswerOption { Id = Guid.NewGuid(), QuestionId = question.Id, OptionText = "Wrong", IsCorrect = false, CreatedAt = DateTime.UtcNow };
            question.Options.Add(correctOpt);
            question.Options.Add(wrongOpt);

            var quiz = new Quiz
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "F4 Quiz",
                MaxAttempts = 3,
                ScorePolicy = "Highest",
                CreatedAt = DateTime.UtcNow
            };
            db.Questions.Add(question);
            db.Quizzes.Add(quiz);
            db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = question.Id, OrderIndex = 1 });
            await db.SaveChangesAsync();

            quizId = quiz.Id;
            questionId = question.Id;
            correctOptionId = correctOpt.Id;
        }

        var client = CreateClient(app, studentId, "student");
        var startResp = await client.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var started = await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options);
        attemptId = started!.AttemptId;

        interceptor.Armed = true;
        var submitResp = await client.PostAsJsonAsync(
            $"/api/v1/quizzes/{quizId}/attempts/{attemptId}/submit",
            new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]));
        submitResp.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        interceptor.Triggered.Should().BeTrue();

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var attempt = await verifyDb.QuizAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        attempt.Status.Should().Be(QuizAttemptStatus.InProgress);
        attempt.SubmittedAt.Should().BeNull();
        attempt.Score.Should().Be(0);

        var quizAnswer = await verifyDb.QuizAnswers.AsNoTracking().SingleAsync(a => a.AttemptId == attemptId && a.QuestionId == questionId);
        quizAnswer.SelectedOptionId.Should().BeNull();
        quizAnswer.IsCorrect.Should().BeFalse();

        (await verifyDb.PointsTransactions.AsNoTracking().CountAsync(p => p.StudentId == studentId)).Should().Be(0);
        var profile = await verifyDb.StudentProfiles.AsNoTracking().SingleAsync(p => p.StudentId == studentId);
        profile.TotalPoints.Should().Be(0);
    }

    private async Task VerifyExerciseSubmitRollbackAsync()
    {
        var interceptor = new TargetedSqlFailureInterceptor("INSERT INTO \"PROGRESS\"");
        await using var app = CreateAppWithInterceptor(interceptor, useFakePassingRunner: true);

        Guid studentId;
        Guid lessonId;
        Guid exerciseId;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, _, lesson) = await SeedCurriculumAsync(db);
            var exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "F4 Exercise",
                Description = "Print 5",
                SolutionCode = "print(5)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(exercise);
            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exercise.Id,
                Input = string.Empty,
                ExpectedOutput = "5",
                IsHidden = false,
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            lessonId = lesson.Id;
            exerciseId = exercise.Id;
        }

        var client = CreateClient(app, studentId, "student");
        interceptor.Armed = true;
        var resp = await client.PostAsJsonAsync(
            $"/api/v1/exercises/{exerciseId}/submit",
            new SubmitExerciseRequest("print(5)"));
        resp.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        interceptor.Triggered.Should().BeTrue();

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        // Stage 3 rolled back: no consumed attempt, no points, no progress row
        (await verifyDb.ExerciseSubmissions.AsNoTracking()
            .CountAsync(s => s.StudentId == studentId && s.ExerciseId == exerciseId && s.AttemptNumber != null))
            .Should().Be(0);
        (await verifyDb.PointsTransactions.AsNoTracking().CountAsync(p => p.StudentId == studentId)).Should().Be(0);
        (await verifyDb.StudentProfiles.AsNoTracking().SingleAsync(p => p.StudentId == studentId))
            .TotalPoints.Should().Be(0);
        (await verifyDb.Progresses.AsNoTracking().CountAsync(p => p.StudentId == studentId && p.LessonId == lessonId))
            .Should().Be(0);
    }

    private async Task VerifyReviewApproveRollbackAsync()
    {
        var interceptor = new TargetedSqlFailureInterceptor("CONTENT_REINDEX_QUEUE");
        await using var app = CreateAppWithInterceptor(interceptor);

        Guid adminId;
        Guid reviewerId;
        Guid unitId;
        Guid revisionId;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            reviewerId = await SeedUserAsync(db, UserRole.Reviewer);
            var (_, unit, _) = await SeedCurriculumAsync(db);
            unitId = unit.Id;

            var rev = new ContentRevision
            {
                Id = Guid.NewGuid(),
                EntityType = "lesson",
                EntityId = null,
                RevisionNumber = 1,
                ContentSnapshot = JsonSerializer.Serialize(new
                {
                    unitId,
                    titleAr = "درس F4",
                    titleEn = "F4 Rollback Lesson",
                    orderIndex = 99
                }),
                AuthorId = adminId,
                Status = RevisionStatus.PendingReview,
                CreatedAt = DateTime.UtcNow
            };
            db.ContentRevisions.Add(rev);
            await db.SaveChangesAsync();
            revisionId = rev.Id;
        }

        var reviewerClient = CreateClient(app, reviewerId, "reviewer");
        interceptor.Armed = true;
        var resp = await reviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{revisionId}/approve",
            new ApproveRevisionRequest("approve"));
        resp.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        interceptor.Triggered.Should().BeTrue();

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var revAfter = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId);
        revAfter.Status.Should().Be(RevisionStatus.PendingReview);
        revAfter.EntityId.Should().BeNull();
        (await verifyDb.Lessons.AsNoTracking().AnyAsync(l => l.UnitId == unitId && l.TitleEn == "F4 Rollback Lesson"))
            .Should().BeFalse();
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(r => r.RevisionId == revisionId)).Should().Be(0);
        (await verifyDb.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == reviewerId)).Should().Be(0);
    }

    private async Task VerifyAccountDeletionRollbackAsync()
    {
        var interceptor = new TargetedSqlFailureInterceptor("DELETE FROM \"COMMUNITY_POSTS\"");
        await using var app = CreateAppWithInterceptor(interceptor);

        Guid studentId;
        string originalEmail;
        string originalName;
        string originalPasswordHash;
        Guid tokenId;
        Guid codeId;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            studentId = await SeedStudentAsync(db);
            var user = await db.Users.SingleAsync(u => u.Id == studentId);
            originalEmail = user.Email;
            originalName = user.FullName;

            var appUser = new AppUser
            {
                Id = studentId,
                UserName = originalEmail,
                Email = originalEmail,
                FullName = originalName,
                EmailConfirmed = true
            };
            (await userManager.CreateAsync(appUser, "SecurePassword123!")).Succeeded.Should().BeTrue();
            originalPasswordHash = appUser.PasswordHash!;

            var token = new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = studentId,
                TokenHash = $"hash_{Guid.NewGuid():N}",
                FamilyId = Guid.NewGuid(),
                ExpiresAt = DateTime.UtcNow.AddDays(7),
                IsRevoked = false,
                CreatedAt = DateTime.UtcNow
            };
            var code = new ParentLinkingCode
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                Code = $"F4{Guid.NewGuid():N}"[..8].ToUpperInvariant(),
                ExpiresAt = DateTime.UtcNow.AddDays(1),
                CreatedAt = DateTime.UtcNow
            };
            var post = new CommunityPost
            {
                Id = Guid.NewGuid(),
                UserId = studentId,
                Title = "F4 Post",
                Content = "Will fail delete",
                CreatedAt = DateTime.UtcNow
            };
            db.RefreshTokens.Add(token);
            db.ParentLinkingCodes.Add(code);
            db.CommunityPosts.Add(post);
            await db.SaveChangesAsync();
            tokenId = token.Id;
            codeId = code.Id;
        }

        var client = CreateClient(app, studentId, "student");
        interceptor.Armed = true;
        var resp = await client.DeleteAsync("/api/v1/users/me");
        resp.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        interceptor.Triggered.Should().BeTrue();

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        // Entire multi-table deletion must roll back cleanly: USERS, AspNetUsers, tokens, linking codes
        var userAfter = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == studentId);
        userAfter.IsActive.Should().BeTrue();
        userAfter.Email.Should().Be(originalEmail);
        userAfter.FullName.Should().Be(originalName);

        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var identityAfter = await verifyUserManager.FindByIdAsync(studentId.ToString());
        identityAfter.Should().NotBeNull();
        identityAfter!.Email.Should().Be(originalEmail);
        identityAfter.FullName.Should().Be(originalName);
        identityAfter.EmailConfirmed.Should().BeTrue();
        identityAfter.PasswordHash.Should().Be(originalPasswordHash);

        var tokenAfter = await verifyDb.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == tokenId);
        tokenAfter.IsRevoked.Should().BeFalse("refresh token revocation must roll back when account deletion fails");

        (await verifyDb.ParentLinkingCodes.AsNoTracking().AnyAsync(c => c.Id == codeId))
            .Should().BeTrue("parent linking codes must roll back when account deletion fails");
    }

    private async Task VerifyConcurrentQuizSubmitAsync()
    {
        Guid studentId;
        Guid quizId;
        Guid questionId;
        Guid correctOptionId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, _, lesson) = await SeedCurriculumAsync(db);

            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                QuestionText = "F4 Race Q",
                QuestionType = "MultipleChoice",
                Difficulty = "Easy",
                CreatedAt = DateTime.UtcNow
            };
            var correct = new AnswerOption { Id = Guid.NewGuid(), QuestionId = question.Id, OptionText = "Right", IsCorrect = true, CreatedAt = DateTime.UtcNow };
            var wrong = new AnswerOption { Id = Guid.NewGuid(), QuestionId = question.Id, OptionText = "Wrong", IsCorrect = false, CreatedAt = DateTime.UtcNow };
            question.Options.Add(correct);
            question.Options.Add(wrong);

            var quiz = new Quiz
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "F4 Concurrent Quiz",
                MaxAttempts = 3,
                ScorePolicy = "Highest",
                CreatedAt = DateTime.UtcNow
            };
            db.Questions.Add(question);
            db.Quizzes.Add(quiz);
            db.QuizQuestions.Add(new QuizQuestion { QuizId = quiz.Id, QuestionId = question.Id, OrderIndex = 1 });
            await db.SaveChangesAsync();

            quizId = quiz.Id;
            questionId = question.Id;
            correctOptionId = correct.Id;
        }

        var starterClient = CreateClient(_factory, studentId, "student");
        var startResp = await starterClient.PostAsync($"/api/v1/quizzes/{quizId}/attempts", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var attemptId = (await startResp.Content.ReadFromJsonAsync<QuizResultDto>(TestJson.Options))!.AttemptId;

        var tasks = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            var c = CreateClient(_factory, studentId, "student");
            return await c.PostAsJsonAsync(
                $"/api/v1/quizzes/{quizId}/attempts/{attemptId}/submit",
                new QuizSubmitRequest([new QuizSubmittedAnswerDto(questionId, correctOptionId)]));
        }));

        var responses = await Task.WhenAll(tasks);
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(5);

        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var ledgerSum = await verifyDb.PointsTransactions.AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .SumAsync(p => p.Points);
        var profile = await verifyDb.StudentProfiles.AsNoTracking().SingleAsync(p => p.StudentId == studentId);
        ledgerSum.Should().Be(5);
        profile.TotalPoints.Should().Be(ledgerSum);
    }

    private async Task VerifyConcurrentLessonExercisesAsync()
    {
        await using var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICodeRunner>();
                services.AddSingleton<ICodeRunner>(new PassingFakeCodeRunner());
            });
        });

        Guid studentId;
        Guid lessonId;
        Guid ex1Id;
        Guid ex2Id;

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            var (_, _, lesson) = await SeedCurriculumAsync(db);
            lessonId = lesson.Id;

            var ex1 = new Exercise { Id = Guid.NewGuid(), LessonId = lessonId, Title = "F4 Ex1", Description = "Print 5", SolutionCode = "print(5)", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var ex2 = new Exercise { Id = Guid.NewGuid(), LessonId = lessonId, Title = "F4 Ex2", Description = "Print 5", SolutionCode = "print(5)", OrderIndex = 2, CreatedAt = DateTime.UtcNow };
            db.Exercises.AddRange(ex1, ex2);
            db.ExerciseTestCases.AddRange(
                new ExerciseTestCase { Id = Guid.NewGuid(), ExerciseId = ex1.Id, Input = string.Empty, ExpectedOutput = "5", IsHidden = false, OrderIndex = 1, CreatedAt = DateTime.UtcNow },
                new ExerciseTestCase { Id = Guid.NewGuid(), ExerciseId = ex2.Id, Input = string.Empty, ExpectedOutput = "5", IsHidden = false, OrderIndex = 1, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            ex1Id = ex1.Id;
            ex2Id = ex2.Id;
        }

        var t1 = Task.Run(() => CreateClient(app, studentId, "student")
            .PostAsJsonAsync($"/api/v1/exercises/{ex1Id}/submit", new SubmitExerciseRequest("print(5)")));
        var t2 = Task.Run(() => CreateClient(app, studentId, "student")
            .PostAsJsonAsync($"/api/v1/exercises/{ex2Id}/submit", new SubmitExerciseRequest("print(5)")));

        var results = await Task.WhenAll(t1, t2);
        results.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var progress = await verifyDb.Progresses.AsNoTracking()
            .SingleAsync(p => p.StudentId == studentId && p.LessonId == lessonId);
        progress.Status.Should().Be(ProgressStatus.Completed);
        progress.CompletionPercentage.Should().Be(100m);

        var ledgerSum = await verifyDb.PointsTransactions.AsNoTracking()
            .Where(p => p.StudentId == studentId)
            .SumAsync(p => p.Points);
        var profile = await verifyDb.StudentProfiles.AsNoTracking().SingleAsync(p => p.StudentId == studentId);
        var expectedTotal = (2 * PointsConstants.ExerciseSolvedPoints) + PointsConstants.LessonCompletionPoints;
        ledgerSum.Should().Be(expectedTotal);
        profile.TotalPoints.Should().Be(expectedTotal);
    }

    private async Task VerifyConcurrentMarkBestAnswerAsync()
    {
        Guid authorId;
        Guid postId;
        Guid answerAId;
        Guid answerBId;

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            authorId = await SeedStudentAsync(db);
            var helperId = await SeedStudentAsync(db);

            var post = new CommunityPost
            {
                Id = Guid.NewGuid(),
                UserId = authorId,
                Title = "F4 Best Answer Race",
                Content = "Which loop is cleaner?",
                CreatedAt = DateTime.UtcNow
            };
            var answerA = new CommunityAnswer { Id = Guid.NewGuid(), PostId = post.Id, UserId = helperId, Content = "Answer A", CreatedAt = DateTime.UtcNow };
            var answerB = new CommunityAnswer { Id = Guid.NewGuid(), PostId = post.Id, UserId = helperId, Content = "Answer B", CreatedAt = DateTime.UtcNow };
            db.CommunityPosts.Add(post);
            db.CommunityAnswers.AddRange(answerA, answerB);
            await db.SaveChangesAsync();

            postId = post.Id;
            answerAId = answerA.Id;
            answerBId = answerB.Id;
        }

        var tasks = Enumerable.Range(0, 6).Select(i => Task.Run(async () =>
        {
            var targetId = i % 2 == 0 ? answerAId : answerBId;
            var client = CreateClient(_factory, authorId, "student");
            return await client.PatchAsync($"/api/v1/community/answers/{targetId}/best", null);
        }));

        var responses = await Task.WhenAll(tasks);
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);

        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var bestCount = await verifyDb.CommunityAnswers.AsNoTracking()
            .CountAsync(a => a.PostId == postId && a.IsBestAnswer);
        bestCount.Should().Be(1, "concurrent MarkBestAnswer calls must preserve the single-best-answer invariant");
    }

    private WebApplicationFactory<Program> CreateAppWithInterceptor(
        TargetedSqlFailureInterceptor interceptor,
        bool useFakePassingRunner = false)
    {
        var isolatedConn = TestConfiguration.EnsureIsolatedTestConnection(
            Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION"));

        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<CodeBacDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.AddDbContext<CodeBacDbContext>(options =>
                {
                    options.UseNpgsql(isolatedConn, npgsql =>
                        npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName));
                    options.AddInterceptors(interceptor);
                });

                if (useFakePassingRunner)
                {
                    services.RemoveAll<ICodeRunner>();
                    services.AddSingleton<ICodeRunner>(new PassingFakeCodeRunner());
                }
            });
        });
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> app, Guid userId, string role)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = await SeedUserAsync(db, UserRole.Student);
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

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"f4_{role.ToString().ToLowerInvariant()}_{id:N}@codebac.test",
            FullName = $"F4 {role} {id:N}",
            Role = role,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Subject Subject, Unit Unit, Lesson Lesson)> SeedCurriculumAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة F4", TitleEn = $"F4 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة F4", TitleEn = "F4 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس F4", TitleEn = "F4 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return (subject, unit, lesson);
    }

    private sealed class PassingFakeCodeRunner : ICodeRunner
    {
        public Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default) =>
            Task.FromResult(new RunResult(true, "Success", 0, "5\n", string.Empty, 5));
    }

    private sealed class TargetedSqlFailureInterceptor : DbCommandInterceptor
    {
        private readonly string _sqlSubstring;
        private int _triggered;

        public TargetedSqlFailureInterceptor(string sqlSubstring)
        {
            _sqlSubstring = sqlSubstring;
        }

        public bool Armed { get; set; }
        public bool Triggered => Volatile.Read(ref _triggered) > 0;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            MaybeThrow(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            MaybeThrow(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void MaybeThrow(DbCommand command)
        {
            if (Armed &&
                command.CommandText.Contains(_sqlSubstring, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _triggered);
                throw new InvalidOperationException($"Injected reliability failure on SQL matching '{_sqlSubstring}'.");
            }
        }
    }
}

