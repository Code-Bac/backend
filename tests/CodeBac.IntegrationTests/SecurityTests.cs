using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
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

