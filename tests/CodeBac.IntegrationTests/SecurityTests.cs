using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CodeBac.IntegrationTests;

public class SecurityTests : IClassFixture<CustomWebApplicationFactory>, IClassFixture<TestWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _authFactory;
    private readonly TestWebApplicationFactory _factory;

    public SecurityTests(CustomWebApplicationFactory authFactory, TestWebApplicationFactory factory)
    {
        _authFactory = authFactory;
        _factory = factory;
    }

    [Fact]
    public void WeakKey_FailsStartup()
    {
        // 1. Short key (< 32 UTF-8 bytes / 256 bits) fails startup via OptionsValidationException
        Action shortKeyStart = () =>
        {
            using var weakFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                TestConfiguration.ApplyHostOverrides(builder);
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Jwt:Key"] = "short-weak-key-16b",
                        ["Jwt:Issuer"] = "CodeBacTest",
                        ["Jwt:Audience"] = "CodeBacTest",
                        ["Jwt:ExpiresMinutes"] = "30"
                    });
                });
                builder.ConfigureServices(TestConfiguration.ApplyDatabaseOverride);
            });
            _ = weakFactory.Services;
        };

        shortKeyStart.Should().Throw<OptionsValidationException>()
            .WithMessage("*32 bytes*");

        // 2. Empty key fails startup
        Action emptyKeyStart = () =>
        {
            using var emptyFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                TestConfiguration.ApplyHostOverrides(builder);
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Jwt:Key"] = "",
                        ["Jwt:Issuer"] = "CodeBacTest",
                        ["Jwt:Audience"] = "CodeBacTest",
                        ["Jwt:ExpiresMinutes"] = "30"
                    });
                });
                builder.ConfigureServices(TestConfiguration.ApplyDatabaseOverride);
            });
            _ = emptyFactory.Services;
        };

        emptyKeyStart.Should().Throw<OptionsValidationException>()
            .WithMessage("*Jwt:Key*");

        // 3. Verify PBKDF2-HMAC-SHA512 (IdentityV3, >= 100k iterations) and pinned HS256 JWT algorithm
        using var scope = _authFactory.Services.CreateScope();
        var hasherOptions = scope.ServiceProvider.GetRequiredService<IOptions<PasswordHasherOptions>>().Value;
        hasherOptions.CompatibilityMode.Should().Be(PasswordHasherCompatibilityMode.IdentityV3);
        hasherOptions.IterationCount.Should().BeGreaterThanOrEqualTo(100_000);

        var jwtBearer = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        jwtBearer.TokenValidationParameters.ValidAlgorithms.Should().NotBeNull();
        jwtBearer.TokenValidationParameters.ValidAlgorithms.Should().ContainSingle(a =>
            string.Equals(a, SecurityAlgorithms.HmacSha256, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CookieFlags()
    {
        var client = _authFactory.CreateClient();
        var email = $"f3_cookie_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        var reg = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "F3 Cookie Student",
            email,
            password,
            confirmPassword = password
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);

        using (var scope = _authFactory.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = await um.FindByEmailAsync(email);
            var token = await um.GenerateEmailConfirmationTokenAsync(user!);
            (await um.ConfirmEmailAsync(user!, token)).Succeeded.Should().BeTrue();
        }

        // 1. Login cookie flags
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var loginCookie = ExtractRefreshSetCookieHeader(login);
        AssertRefreshCookieFlags(loginCookie);

        var token1 = ExtractRawToken(loginCookie);

        // 2. Refresh cookie flags + A4 reuse detection still enforced
        using var refreshReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshReq1.Headers.Add("Cookie", $"refresh_token={token1}");
        var refresh1 = await client.SendAsync(refreshReq1);
        refresh1.StatusCode.Should().Be(HttpStatusCode.OK);
        var rotatedCookie = ExtractRefreshSetCookieHeader(refresh1);
        AssertRefreshCookieFlags(rotatedCookie);
        var token2 = ExtractRawToken(rotatedCookie);
        token2.Should().NotBe(token1);

        // Replay old token1 -> reuse detected (401 + revokes token2 family)
        using var replayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        replayReq.Headers.Add("Cookie", $"refresh_token={token1}");
        var replayResp = await client.SendAsync(replayReq);
        replayResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Token2 in the same family must now be rejected too
        using var afterReuseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        afterReuseReq.Headers.Add("Cookie", $"refresh_token={token2}");
        var afterReuseResp = await client.SendAsync(afterReuseReq);
        afterReuseResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 3. Logout cookie deletion carries matching hardened flags
        var login2 = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        login2.StatusCode.Should().Be(HttpStatusCode.OK);
        var login2Body = await login2.Content.ReadAsStringAsync();
        var accessToken = JsonDocument.Parse(login2Body).RootElement.GetProperty("accessToken").GetString()!;
        var token3 = ExtractRawToken(ExtractRefreshSetCookieHeader(login2));
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutReq.Headers.Add("Cookie", $"refresh_token={token3}");
        var logoutResp = await client.SendAsync(logoutReq);
        logoutResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var logoutCookie = ExtractRefreshSetCookieHeader(logoutResp);
        AssertRefreshCookieFlags(logoutCookie);

        // 4. Account deletion clears refresh_token with the exact same Path=/api/v1/auth & hardened flags
        using var deleteReq = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/users/me");
        deleteReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var deleteResp = await client.SendAsync(deleteReq);
        deleteResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var deleteCookie = ExtractRefreshSetCookieHeader(deleteResp);
        AssertRefreshCookieFlags(deleteCookie);
    }

    [Fact]
    public async Task NoPiiInOutboundRequests()
    {
        const string piiEmail = "f3.sensitive.student@codebac.test";
        const string piiName = "F3 Secret FullName";

        var aiRecorder = new RecordingStubHandler(req =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            var json = path switch
            {
                "/tutor/ask" => """{"answer":"Step 1: check your loop condition?","outOfScope":false,"sources":[]}""",
                "/internal/hint" => """{"hint":"Check your input parsing."}""",
                _ => """{"ok":true}"""
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var runnerRecorder = new RecordingStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new RunResult(true, "Success", 0, "5\n", string.Empty, 10))
        });

        await using var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "f3-ai-key",
                    ["AiService:TimeoutSeconds"] = "5",
                    ["Runner:BaseUrl"] = "https://runner.fake.local",
                    ["Runner:InternalKey"] = "f3-runner-key",
                    ["Runner:EnableLocalFallback"] = "false",
                    ["Runner:TimeoutSeconds"] = "5"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = aiRecorder);
                });
                services.Configure<HttpClientFactoryOptions>(nameof(ICodeRunner), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = runnerRecorder);
                });
            });
        });

        Guid studentId;
        Guid lessonId;
        Guid exerciseId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = Guid.NewGuid();
            db.Users.Add(new User
            {
                Id = studentId,
                Email = piiEmail,
                FullName = piiName,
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

            var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة F3", TitleEn = $"F3 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
            var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة F3", TitleEn = "F3 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس F3", TitleEn = "F3 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                Title = "F3 Exercise",
                Description = "Print 5",
                SolutionCode = "print(5)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Subjects.Add(subject);
            db.Units.Add(unit);
            db.Lessons.Add(lesson);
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

        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");
        client.DefaultRequestHeaders.Add("X-Test-Email", piiEmail);

        (await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Help with loops", lessonId, language = "en", mode = "solver", exerciseId }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/v1/exercises/{exerciseId}/hints", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync("/api/v1/code/run", new RunRequest("python", "print(5)", null, 2)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"/api/v1/exercises/{exerciseId}/submit", new SubmitExerciseRequest("print(5)")))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        aiRecorder.Captured.Should().HaveCountGreaterThanOrEqualTo(2);
        runnerRecorder.Captured.Should().HaveCountGreaterThanOrEqualTo(2);

        foreach (var call in aiRecorder.Captured.Concat(runnerRecorder.Captured))
        {
            call.Uri.Should().NotContainEquivalentOf(piiEmail);
            call.Uri.Should().NotContainEquivalentOf(piiName);
            call.Uri.Should().NotContainEquivalentOf(studentId.ToString());

            call.Body.Should().NotContainEquivalentOf(piiEmail);
            call.Body.Should().NotContainEquivalentOf(piiName);
            call.Body.Should().NotContainEquivalentOf(studentId.ToString());

            call.Headers.Should().NotContainKey("Authorization");
            var allHeaderValues = string.Join(" ", call.Headers.Values.SelectMany(v => v));
            allHeaderValues.Should().NotContainEquivalentOf(piiEmail);
            allHeaderValues.Should().NotContainEquivalentOf(piiName);
            allHeaderValues.Should().NotContainEquivalentOf(studentId.ToString());
        }
    }

    [Fact]
    public async Task SecurityHeaders_And_AuthNoStoreCache_AreApplied()
    {
        var client = _authFactory.CreateClient();
        var healthResp = await client.GetAsync("/health");
        healthResp.StatusCode.Should().Be(HttpStatusCode.OK);
        healthResp.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        healthResp.Headers.GetValues("X-Frame-Options").Should().Contain("DENY");
        healthResp.Headers.GetValues("Referrer-Policy").Should().Contain("no-referrer");
        healthResp.Headers.GetValues("Content-Security-Policy").Should().Contain("default-src 'none'; frame-ancestors 'none'");

        var authResp = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = $"hdr_{Guid.NewGuid():N}@codebac.test",
            password = "WrongPassword123!"
        });
        authResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        authResp.Headers.CacheControl?.NoStore.Should().BeTrue();
    }

    [Fact]
    public async Task ResetPassword_ReturnsUniform400_PreventingEmailEnumeration()
    {
        var client = _authFactory.CreateClient();
        var existingEmail = $"sec_reset_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        var reg = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Reset Test Student",
            email = existingEmail,
            password,
            confirmPassword = password
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);

        var unknownResp = await client.PostAsJsonAsync("/api/v1/auth/reset-password", new
        {
            email = $"missing_{Guid.NewGuid():N}@codebac.test",
            token = "invalid-token",
            newPassword = "NewSecurePassword123!"
        });
        var existingBadTokenResp = await client.PostAsJsonAsync("/api/v1/auth/reset-password", new
        {
            email = existingEmail,
            token = "invalid-token",
            newPassword = "NewSecurePassword123!"
        });

        unknownResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        existingBadTokenResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var unknownDoc = JsonDocument.Parse(await unknownResp.Content.ReadAsStringAsync());
        using var existingDoc = JsonDocument.Parse(await existingBadTokenResp.Content.ReadAsStringAsync());
        unknownDoc.RootElement.GetProperty("detail").GetString()
            .Should().Be(existingDoc.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task SuspendedUser_JwtIsImmediatelyRejected()
    {
        var client = _authFactory.CreateClient();
        var email = $"sec_ban_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        var reg = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Ban Target Student",
            email,
            password,
            confirmPassword = password
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);

        Guid studentId;
        using (var scope = _authFactory.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var appUser = await um.FindByEmailAsync(email);
            var token = await um.GenerateEmailConfirmationTokenAsync(appUser!);
            await um.ConfirmEmailAsync(appUser!, token);
            var domainUser = await db.Users.FirstAsync(u => u.Id == appUser!.Id);
            domainUser.EmailVerified = true;
            await db.SaveChangesAsync();
            studentId = appUser!.Id;
        }

        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var loginDoc = JsonDocument.Parse(await loginResp.Content.ReadAsStringAsync());
        var accessToken = loginDoc.RootElement.GetProperty("accessToken").GetString()!;

        // Valid before suspension
        using (var beforeReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me"))
        {
            beforeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            (await client.SendAsync(beforeReq)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Suspend user and invalidate cache
        using (var scope = _authFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var user = await db.Users.FirstAsync(u => u.Id == studentId);
            user.IsActive = false;
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IUserSessionValidator>().InvalidateUser(studentId);
        }

        // Previously issued JWT must now be rejected immediately
        using (var afterReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me"))
        {
            afterReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            (await client.SendAsync(afterReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task MockExamsList_IsolatesAttemptsAndScoresPerStudent()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentA = Guid.NewGuid();
        var studentB = Guid.NewGuid();
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"SecSub_{Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var exam = new MockExam { Id = Guid.NewGuid(), SubjectId = subject.Id, Title = "Sec Mock Exam", DurationMinutes = 30, MaxAttempts = 2, ScorePolicy = "highest", CreatedAt = DateTime.UtcNow };

        db.Users.AddRange(
            new User { Id = studentA, Email = $"ma_{studentA:N}@codebac.test", FullName = "Student A", Role = UserRole.Student, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = studentB, Email = $"mb_{studentB:N}@codebac.test", FullName = "Student B", Role = UserRole.Student, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow });
        db.Subjects.Add(subject);
        db.MockExams.Add(exam);
        db.MockExamAttempts.Add(new MockExamAttempt
        {
            Id = Guid.NewGuid(),
            ExamId = exam.Id,
            StudentId = studentA,
            StartedAt = DateTime.UtcNow.AddMinutes(-10),
            SubmittedAt = DateTime.UtcNow.AddMinutes(-5),
            Score = 95,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var clientB = _factory.CreateAuthenticatedClient(studentB);
        var resp = await clientB.GetAsync($"/api/v1/mock-exams?subjectId={subject.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var exams = await resp.Content.ReadFromJsonAsync<List<MockExamSummaryDto>>(TestJson.Options);
        var target = exams!.Single(e => e.ExamId == exam.Id);
        target.AttemptsUsed.Should().Be(0, "Student B must never see Student A's attempt count");
        target.AttemptsRemaining.Should().Be(2);
        target.BestScore.Should().BeNull("Student B must never see Student A's score");
    }

    [Fact]
    public async Task ExercisesAndGovernance_EnforceRoleAndMakerCheckerGuards()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var adminId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        db.Users.AddRange(
            new User { Id = adminId, Email = $"adm_{adminId:N}@codebac.test", FullName = "Admin One", Role = UserRole.Admin, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow },
            new User { Id = parentId, Email = $"par_{parentId:N}@codebac.test", FullName = "Parent One", Role = UserRole.Parent, IsActive = true, EmailVerified = true, CreatedAt = DateTime.UtcNow });

        var selfRev = new ContentRevision
        {
            Id = Guid.NewGuid(),
            EntityType = "subject",
            AuthorId = adminId,
            Status = RevisionStatus.PendingReview,
            ContentSnapshot = "{\"titleAr\":\"ت\",\"titleEn\":\"T\",\"orderIndex\":1}",
            CreatedAt = DateTime.UtcNow
        };
        db.ContentRevisions.Add(selfRev);
        await db.SaveChangesAsync();

        // Non-student cannot submit exercises
        var parentClient = _factory.CreateAuthenticatedClient(parentId, "parent");
        (await parentClient.PostAsJsonAsync($"/api/v1/exercises/{Guid.NewGuid()}/submit", new SubmitExerciseRequest("print(1)")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Admin cannot demote themselves via promote-reviewer
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        (await adminClient.PostAsync($"/api/v1/admin/users/{adminId}/promote-reviewer", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Reviewer cannot approve their own authored revision
        var selfReviewerClient = _factory.CreateAuthenticatedClient(adminId, "reviewer");
        (await selfReviewerClient.PostAsJsonAsync($"/api/v1/review/revisions/{selfRev.Id}/approve", new { comments = "self" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public void SolutionLeakGuard_DetectsTildeFencesIndentedBlocksAndCompactVariants()
    {
        var solutions = new[] { "total = a + b\nprint(total)" };
        SolutionLeakGuard.ContainsBlockedSolution("~~~python\nprint(1)\n~~~", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("Try:\n    total = a + b\n    print(total)", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("Just write total=a+b print(total)", solutions).Should().BeTrue();
        SolutionLeakGuard.ContainsBlockedSolution("Think about adding the two variables before outputting.", solutions).Should().BeFalse();
    }

    [Fact]
    public async Task CookieCsrfGuard_ProductionEnforcesAllowedOriginAndReferer()
    {
        await using var prodFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            TestConfiguration.ApplyHostOverrides(builder);
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Jwt:Key"] = TestConfiguration.JwtKey,
                    ["Jwt:Issuer"] = TestConfiguration.JwtIssuer,
                    ["Jwt:Audience"] = TestConfiguration.JwtAudience,
                    ["Jwt:ExpiresMinutes"] = "30",
                    ["Cors:AllowedOrigins:0"] = "https://codebac.vercel.app"
                });
            });
            builder.ConfigureServices(TestConfiguration.ApplyDatabaseOverride);
        });

        using var client = prodFactory.CreateClient();

        // Missing Origin/Referer -> 403 Forbidden
        (await client.PostAsync("/api/v1/auth/logout", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsync("/api/v1/auth/refresh", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Disallowed Origin -> 403 Forbidden
        using (var evilReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout"))
        {
            evilReq.Headers.Add("Origin", "https://evil.example");
            (await client.SendAsync(evilReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // Allowed Origin passes CSRF guard (204 on /logout, 401 on /refresh without cookie)
        using (var allowedLogout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout"))
        {
            allowedLogout.Headers.Add("Origin", "https://codebac.vercel.app");
            (await client.SendAsync(allowedLogout)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        using (var allowedRefresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh"))
        {
            allowedRefresh.Headers.Add("Origin", "https://codebac.vercel.app");
            (await client.SendAsync(allowedRefresh)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // Referer fallback from allowed origin passes CSRF guard
        using (var refererReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout"))
        {
            refererReq.Headers.Add("Referer", "https://codebac.vercel.app/dashboard");
            (await client.SendAsync(refererReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
    }

    private static string ExtractRefreshSetCookieHeader(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie")
            .Single(v => v.StartsWith("refresh_token=", StringComparison.OrdinalIgnoreCase));

    private static string ExtractRawToken(string setCookieHeader) =>
        setCookieHeader.Split(';')[0]["refresh_token=".Length..];

    private static void AssertRefreshCookieFlags(string setCookieHeader)
    {
        var parts = setCookieHeader.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        parts.Should().Contain(p => string.Equals(p, "httponly", StringComparison.OrdinalIgnoreCase));
        parts.Should().Contain(p => string.Equals(p, "secure", StringComparison.OrdinalIgnoreCase));
        parts.Should().Contain(p => string.Equals(p, "samesite=none", StringComparison.OrdinalIgnoreCase));
        parts.Should().Contain(p => string.Equals(p, "path=/api/v1/auth", StringComparison.OrdinalIgnoreCase));
    }

    private sealed record CapturedOutboundCall(
        string Uri,
        string Body,
        Dictionary<string, IEnumerable<string>> Headers);

    private sealed class RecordingStubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public ConcurrentQueue<CapturedOutboundCall> Captured { get; } = new();

        public RecordingStubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;
            var headers = request.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
            if (request.Content is not null)
            {
                foreach (var ch in request.Content.Headers)
                {
                    headers[ch.Key] = ch.Value;
                }
            }
            Captured.Enqueue(new CapturedOutboundCall(request.RequestUri?.ToString() ?? string.Empty, body, headers));
            return _responder(request);
        }
    }
}

