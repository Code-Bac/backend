using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace CodeBac.IntegrationTests;

public class ObservabilityTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ObservabilityTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LogFields()
    {
        var sink = new CapturingLogEventSink();
        using var factory = CreateObservedFactory(sink);

        var (studentId, studentEmail, studentPassword, adminId, reviewerId, exerciseId, revisionApproveId, revisionChangesId) =
            await SeedLogFieldsFixtureAsync(factory);

        // 1. Auth login structured log
        using var anonClient = factory.CreateClient();
        var loginCorrelation = $"obs-login-{Guid.NewGuid():N}";
        using var loginReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = studentEmail, password = studentPassword })
        };
        loginReq.Headers.Add("X-Correlation-Id", loginCorrelation);
        var loginResp = await anonClient.SendAsync(loginReq);
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("AuthController")
            && HasProperty(e, "Event", "login")
            && HasProperty(e, "UserId", studentId.ToString())
            && HasProperty(e, "Role", "student")
            && HasProperty(e, "CorrelationId", loginCorrelation),
            "auth login must emit structured Event, UserId, Role, and CorrelationId fields");

        // 2. Points service structured log
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var points = scope.ServiceProvider.GetRequiredService<IPointsService>();
            var awarded = await points.AwardOnceAsync(studentId, 15, $"obs_test:{Guid.NewGuid():N}", DateTime.UtcNow);
            awarded.Should().Be(15);
        }

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("PointsService")
            && HasProperty(e, "Event", "awarded")
            && HasProperty(e, "StudentId", studentId.ToString())
            && HasProperty(e, "PointsAwarded", "15")
            && e.Properties.ContainsKey("BadgesGranted"),
            "points awards must emit structured Event, StudentId, PointsAwarded, and BadgesGranted fields");

        // 3. Exercise attempt structured log
        using var studentClient = CreateAuthenticatedClient(factory, studentId, "student");
        var attemptCorrelation = $"obs-attempt-{Guid.NewGuid():N}";
        using var submitReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/exercises/{exerciseId}/submit")
        {
            Content = JsonContent.Create(new { code = "print('42')", language = "python" })
        };
        submitReq.Headers.Add("X-Correlation-Id", attemptCorrelation);
        var submitResp = await studentClient.SendAsync(submitReq);
        submitResp.StatusCode.Should().Be(HttpStatusCode.OK);

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("ExercisesController")
            && HasProperty(e, "Event", "submitted")
            && HasProperty(e, "StudentId", studentId.ToString())
            && HasProperty(e, "ExerciseId", exerciseId.ToString())
            && HasProperty(e, "AttemptNumber", "1")
            && HasProperty(e, "IsCorrect", "True")
            && e.Properties.ContainsKey("SubmissionId")
            && e.Properties.ContainsKey("Status")
            && e.Properties.ContainsKey("PointsAwarded")
            && HasProperty(e, "CorrelationId", attemptCorrelation),
            "exercise attempts must emit structured Event, SubmissionId, AttemptNumber, StudentId, ExerciseId, Status, IsCorrect, PointsAwarded, and CorrelationId");

        // Verify post-commit points award log fires on the real transactional HTTP endpoint path.
        sink.Entries.Should().Contain(e =>
            e.Category.Contains("ExercisesController")
            && HasProperty(e, "Event", "awarded")
            && HasProperty(e, "StudentId", studentId.ToString())
            && HasProperty(e, "Source", "exercise_submission")
            && e.Properties.ContainsKey("PointsAwarded")
            && HasProperty(e, "CorrelationId", attemptCorrelation),
            "transactional exercise submission must emit post-commit Points awarded structured log");

        // Verify console output template actually renders CorrelationId and UserId.
        var renderedRequestLog = sink.Entries.FirstOrDefault(e =>
            e.Message.Contains("/api/v1/exercises/", StringComparison.OrdinalIgnoreCase)
            && HasProperty(e, "CorrelationId", attemptCorrelation));
        renderedRequestLog.Should().NotBeNull();
        renderedRequestLog!.RenderedConsoleLine.Should().Contain(attemptCorrelation);
        renderedRequestLog.RenderedConsoleLine.Should().Contain(studentId.ToString());

        // 4. Reviewer approval & request-changes structured logs
        using var reviewerClient = CreateAuthenticatedClient(factory, reviewerId, "reviewer");
        var approveCorrelation = $"obs-approve-{Guid.NewGuid():N}";
        using var approveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/review/revisions/{revisionApproveId}/approve");
        approveReq.Headers.Add("X-Correlation-Id", approveCorrelation);
        (await reviewerClient.SendAsync(approveReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("ReviewController")
            && HasProperty(e, "Action", "REVISION_APPROVED")
            && HasProperty(e, "RevisionId", revisionApproveId.ToString())
            && HasProperty(e, "ReviewerId", reviewerId.ToString())
            && e.Properties.ContainsKey("EntityType")
            && e.Properties.ContainsKey("EntityId")
            && HasProperty(e, "CorrelationId", approveCorrelation),
            "review approvals must emit structured Action, RevisionId, EntityType, EntityId, ReviewerId, and CorrelationId");

        var changesCorrelation = $"obs-changes-{Guid.NewGuid():N}";
        using var changesReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/review/revisions/{revisionChangesId}/request-changes")
        {
            Content = JsonContent.Create(new { comments = "Please clarify example." })
        };
        changesReq.Headers.Add("X-Correlation-Id", changesCorrelation);
        (await reviewerClient.SendAsync(changesReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("ReviewController")
            && HasProperty(e, "Action", "REVISION_CHANGES_REQUESTED")
            && HasProperty(e, "RevisionId", revisionChangesId.ToString())
            && HasProperty(e, "ReviewerId", reviewerId.ToString())
            && HasProperty(e, "CorrelationId", changesCorrelation),
            "review change requests must emit structured Action, RevisionId, ReviewerId, and CorrelationId");

        // 5. Admin governance action structured log
        using var adminClient = CreateAuthenticatedClient(factory, adminId, "admin");
        var adminCorrelation = $"obs-admin-{Guid.NewGuid():N}";
        using var suspendReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/admin/users/{studentId}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        suspendReq.Headers.Add("X-Correlation-Id", adminCorrelation);
        (await adminClient.SendAsync(suspendReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("AdminController")
            && HasProperty(e, "Action", "USER_SUSPENDED")
            && HasProperty(e, "TargetUser", studentId.ToString())
            && HasProperty(e, "AdminId", adminId.ToString())
            && HasProperty(e, "CorrelationId", adminCorrelation),
            "admin actions must emit structured Action, TargetUser, AdminId, and CorrelationId");

        // Verify newly added admin content revision log site.
        var createRevCorrelation = $"obs-adm-create-{Guid.NewGuid():N}";
        using var createRevReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/content/lesson?draft=true")
        {
            Content = JsonContent.Create(new
            {
                unitId = (await GetAnyUnitIdAsync(factory)),
                titleAr = "درس جديد",
                titleEn = $"Obs Admin Lesson {Guid.NewGuid():N}"
            })
        };
        createRevReq.Headers.Add("X-Correlation-Id", createRevCorrelation);
        (await adminClient.SendAsync(createRevReq)).StatusCode.Should().Be(HttpStatusCode.Created);

        sink.Entries.Should().Contain(e =>
            e.Category.Contains("AdminController")
            && HasProperty(e, "Action", "CONTENT_REVISION_CREATED")
            && HasProperty(e, "EntityType", "lesson")
            && HasProperty(e, "AdminId", adminId.ToString())
            && e.Properties.ContainsKey("RevisionId")
            && HasProperty(e, "CorrelationId", createRevCorrelation),
            "admin content revision creation must emit post-commit structured Action, RevisionId, EntityType, AdminId, and CorrelationId");
    }

    private static async Task<Guid> GetAnyUnitIdAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        return db.Units.Select(u => u.Id).First();
    }

    [Fact]
    public async Task CorrelationPropagation()
    {
        var sink = new CapturingLogEventSink();
        var capturedAi = new ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>();
        var capturedRunner = new ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>();

        using var factory = CreateObservedFactory(sink, capturedAi, capturedRunner);

        var studentId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.Users.Add(new User
            {
                Id = studentId,
                FullName = "Obs Propagation Student",
                Email = $"obs_prop_{studentId:N}@codebac.test",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var client = CreateAuthenticatedClient(factory, studentId, "student");

        // Auto-generated correlation ID on responses without an incoming header
        var autoResp = await client.GetAsync("/api/v1/subjects");
        autoResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var autoCorrelation = autoResp.Headers.GetValues("X-Correlation-Id").Single();
        autoCorrelation.Should().NotBeNullOrWhiteSpace();

        // Explicit correlation ID propagated to AI outbound call AND emitted in logs
        var aiCorrelation = $"obs-ai-{Guid.NewGuid():N}";
        using var aiReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/tutor")
        {
            Content = JsonContent.Create(new { query = "What is a variable?" })
        };
        aiReq.Headers.Add("X-Correlation-Id", aiCorrelation);
        var aiResp = await client.SendAsync(aiReq);
        aiResp.StatusCode.Should().Be(HttpStatusCode.OK);
        aiResp.Headers.GetValues("X-Correlation-Id").Single().Should().Be(aiCorrelation);

        capturedAi.Should().Contain(x =>
            x.Uri.AbsolutePath.EndsWith("/tutor/ask", StringComparison.OrdinalIgnoreCase)
            && x.CorrelationId == aiCorrelation);

        // Explicit correlation ID propagated to Runner outbound call AND emitted in logs
        var runnerCorrelation = $"obs-runner-{Guid.NewGuid():N}";
        using var runReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/code/run")
        {
            Content = JsonContent.Create(new RunRequest("python", "print('ok')"))
        };
        runReq.Headers.Add("X-Correlation-Id", runnerCorrelation);
        var runResp = await client.SendAsync(runReq);
        runResp.StatusCode.Should().Be(HttpStatusCode.OK);
        runResp.Headers.GetValues("X-Correlation-Id").Single().Should().Be(runnerCorrelation);

        capturedRunner.Should().Contain(x =>
            x.Uri.AbsolutePath.EndsWith("/run", StringComparison.OrdinalIgnoreCase)
            && x.CorrelationId == runnerCorrelation);

        sink.Entries.Should().Contain(e => HasProperty(e, "CorrelationId", aiCorrelation));
        sink.Entries.Should().Contain(e => HasProperty(e, "CorrelationId", runnerCorrelation));
    }

    [Fact]
    public async Task NoSecretsLogged()
    {
        var sink = new CapturingLogEventSink();
        const string aiInternalKey = "SUPER_SECRET_AI_INTERNAL_KEY_987654";
        const string runnerInternalKey = "SUPER_SECRET_RUNNER_KEY_123456";
        var capturedAi = new ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>();
        var capturedRunner = new ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>();

        using var factory = CreateObservedFactory(
            sink,
            capturedAi: capturedAi,
            capturedRunner: capturedRunner,
            aiInternalKey: aiInternalKey,
            runnerInternalKey: runnerInternalKey);

        using var anonClient = factory.CreateClient();
        var unique = Guid.NewGuid().ToString("N");
        var email = $"obs_secret_{unique}@codebac.test";
        var fullName = $"ObsSecretName_{unique}";
        var password = $"ObsPass!_{unique}";
        var newPassword = $"ObsNewPass!_{unique}";

        // 1. Register student (triggers EmailSender confirmation link)
        var regResp = await anonClient.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName,
            email,
            password,
            confirmPassword = password
        });
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Forgot password (triggers EmailSender reset link)
        var forgotResp = await anonClient.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email });
        forgotResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Confirm email in DB so login & change-password execute end-to-end
        Guid studentId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var appUser = (await userManager.FindByEmailAsync(email))!;
            studentId = appUser.Id;
            appUser.EmailConfirmed = true;
            await userManager.UpdateAsync(appUser);
            var domainUser = (await db.Users.FindAsync(studentId))!;
            domainUser.EmailVerified = true;
            await db.SaveChangesAsync();
        }

        // 3. Login (produces JWT access token and refresh cookie)
        var loginResp = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var authBody = await loginResp.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        var accessToken = authBody!.AccessToken;
        string? refreshCookieValue = null;
        if (loginResp.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            var raw = setCookies.FirstOrDefault(c => c.StartsWith("refresh_token=", StringComparison.OrdinalIgnoreCase));
            if (raw is not null)
            {
                refreshCookieValue = raw.Split(';', 2)[0]["refresh_token=".Length..];
            }
        }

        // 4. Change password (uses test auth handler; we also assert accessToken never appears in logs)
        using var authedClient = CreateAuthenticatedClient(factory, studentId, "student");
        var changeResp = await authedClient.PostAsJsonAsync("/api/v1/auth/change-password", new
        {
            currentPassword = password,
            newPassword,
            confirmPassword = newPassword
        });
        changeResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 5. Outbound AI & Runner calls
        using var testStudentClient = CreateAuthenticatedClient(factory, studentId, "student");
        (await testStudentClient.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Hello tutor" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await testStudentClient.PostAsJsonAsync("/api/v1/code/run", new RunRequest("python", "print(1)")))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Ensure the configured internal keys were actually attached outbound (prevents vacuous NotContain checks).
        capturedAi.Should().Contain(x => x.InternalKey == aiInternalKey);
        capturedRunner.Should().Contain(x => x.InternalKey == runnerInternalKey);

        sink.Entries.Should().NotBeEmpty("the test sink must capture real request/application logs");
        var combinedLogs = string.Join("\n", sink.Entries.Select(e => e.Dump()));

        var forbiddenValues = new List<(string Label, string Value)>
        {
            ("email", email),
            ("fullName", fullName),
            ("password", password),
            ("newPassword", newPassword),
            ("accessToken", accessToken),
            ("aiInternalKey", aiInternalKey),
            ("runnerInternalKey", runnerInternalKey),
            ("confirmationLink", "confirm-email?"),
            ("resetLink", "reset-password?")
        };
        refreshCookieValue.Should().NotBeNullOrWhiteSpace("login must issue a refresh_token cookie whose value is checked against logs");
        forbiddenValues.Add(("refreshToken", refreshCookieValue!));

        foreach (var (label, value) in forbiddenValues)
        {
            combinedLogs.Should().NotContain(value, $"logs must never expose {label}");
        }
    }

    private static HttpClient CreateAuthenticatedClient(
        WebApplicationFactory<Program> factory,
        Guid userId,
        string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private WebApplicationFactory<Program> CreateObservedFactory(
        CapturingLogEventSink sink,
        ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>? capturedAi = null,
        ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>? capturedRunner = null,
        string aiInternalKey = "obs-ai-key",
        string runnerInternalKey = "obs-runner-key")
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = aiInternalKey,
                    ["Runner:BaseUrl"] = "https://runner.fake.local",
                    ["Runner:InternalKey"] = runnerInternalKey,
                    ["Runner:UseLocalSandbox"] = "false"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ILogEventSink>(sink);

                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b =>
                    {
                        b.PrimaryHandler = new RecordingHandler(
                            capturedAi,
                            """{"answer":"Try breaking the problem down.","sources":[{"sourceType":"lesson","sourceId":"l-1","title":"Lesson 1"}],"outOfScope":false}""");
                    });
                });

                services.Configure<HttpClientFactoryOptions>(nameof(ICodeRunner), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b =>
                    {
                        b.PrimaryHandler = new RecordingHandler(
                            capturedRunner,
                            """{"success":true,"executionStatus":"Success","exitCode":0,"stdout":"42\n","stderr":"","executionTimeMs":5}""");
                    });
                });
            });
        });
    }

    private static async Task<(Guid StudentId, string StudentEmail, string StudentPassword, Guid AdminId, Guid ReviewerId, Guid ExerciseId, Guid RevisionApproveId, Guid RevisionChangesId)>
        SeedLogFieldsFixtureAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var unique = Guid.NewGuid().ToString("N");
        var studentId = Guid.NewGuid();
        var studentEmail = $"obs_stu_{unique}@codebac.test";
        const string studentPassword = "ObsLogin!123";

        var appUser = new AppUser
        {
            Id = studentId,
            UserName = studentEmail,
            Email = studentEmail,
            FullName = "Obs Student",
            EmailConfirmed = true
        };
        (await userManager.CreateAsync(appUser, studentPassword)).Succeeded.Should().BeTrue();
        await userManager.AddToRoleAsync(appUser, "Student");

        var adminId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        db.Users.AddRange(
            new User { Id = studentId, Email = studentEmail, FullName = "Obs Student", Role = UserRole.Student, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = adminId, Email = $"obs_adm_{unique}@codebac.test", FullName = "Obs Admin", Role = UserRole.Admin, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = reviewerId, Email = $"obs_rev_{unique}@codebac.test", FullName = "Obs Reviewer", Role = UserRole.Reviewer, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow });
        db.StudentProfiles.Add(new StudentProfile { StudentId = studentId, TotalPoints = 0, LeaderboardOptIn = true, CreatedAt = DateTime.UtcNow });

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة مراقبة", TitleEn = $"Obs Subject {unique}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Obs Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Obs Lesson", Content = "Content", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Obs Exercise",
            Description = "Print 42",
            StarterCode = "",
            SolutionCode = "print('42')",
            CreatedAt = DateTime.UtcNow
        };
        exercise.TestCases.Add(new ExerciseTestCase { Id = Guid.NewGuid(), ExerciseId = exercise.Id, Input = "", ExpectedOutput = "42", IsHidden = false });

        var revApprove = new ContentRevision
        {
            Id = Guid.NewGuid(),
            EntityType = "lesson",
            EntityId = lesson.Id,
            RevisionNumber = 1,
            ContentSnapshot = JsonSerializer.Serialize(new { unitId = unit.Id, titleAr = "درس محدث", titleEn = "Updated Obs Lesson", content = "Updated", orderIndex = 1 }),
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };
        var revChanges = new ContentRevision
        {
            Id = Guid.NewGuid(),
            EntityType = "lesson",
            EntityId = lesson.Id,
            RevisionNumber = 2,
            ContentSnapshot = JsonSerializer.Serialize(new { unitId = unit.Id, titleAr = "درس 2", titleEn = "Obs Lesson 2", content = "Body", orderIndex = 1 }),
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.ContentRevisions.AddRange(revApprove, revChanges);
        await db.SaveChangesAsync();

        return (studentId, studentEmail, studentPassword, adminId, reviewerId, exercise.Id, revApprove.Id, revChanges.Id);
    }

    private static bool HasProperty(LogEntry entry, string key, string expected) =>
        entry.Properties.TryGetValue(key, out var val)
        && string.Equals(val, expected, StringComparison.OrdinalIgnoreCase);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>? _captured;
        private readonly string _jsonBody;

        public RecordingHandler(ConcurrentQueue<(Uri Uri, string? CorrelationId, string? InternalKey)>? captured, string jsonBody)
        {
            _captured = captured;
            _jsonBody = jsonBody;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var correlationId = request.Headers.TryGetValues("X-Correlation-Id", out var vals)
                ? vals.FirstOrDefault()
                : null;
            var internalKey = request.Headers.TryGetValues("X-Internal-Key", out var keyVals)
                ? keyVals.FirstOrDefault()
                : null;
            _captured?.Enqueue((request.RequestUri!, correlationId, internalKey));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_jsonBody, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed record LogEntry(
        string Category,
        LogEventLevel Level,
        string Message,
        string RenderedConsoleLine,
        Dictionary<string, string?> Properties)
    {
        public string Dump() =>
            $"{Category} [{Level}] {RenderedConsoleLine} | {string.Join(", ", Properties.Select(kv => $"{kv.Key}={kv.Value}"))}";
    }

    private sealed class CapturingLogEventSink : ILogEventSink
    {
        private static readonly MessageTemplateTextFormatter ConsoleFormatter =
            new(Program.ConsoleOutputTemplate);

        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public void Emit(LogEvent logEvent)
        {
            var props = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in logEvent.Properties)
            {
                props[kv.Key] = Unquote(kv.Value);
            }

            var category = props.TryGetValue("SourceContext", out var sc) && sc is not null
                ? sc
                : string.Empty;

            var message = logEvent.RenderMessage();
            if (logEvent.Exception is not null)
            {
                message += " | EX: " + logEvent.Exception.Message;
            }

            using var sw = new StringWriter();
            ConsoleFormatter.Format(logEvent, sw);

            Entries.Enqueue(new LogEntry(category, logEvent.Level, message, sw.ToString(), props));
        }

        private static string Unquote(LogEventPropertyValue value) =>
            value is ScalarValue { Value: var scalar }
                ? scalar?.ToString() ?? string.Empty
                : value.ToString();
    }
}

