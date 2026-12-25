using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.IntegrationTests.Fakes;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class AiContractTests : IClassFixture<TestWebApplicationFactory>, IClassFixture<CustomWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly CustomWebApplicationFactory _authFactory;

    public AiContractTests(TestWebApplicationFactory factory, CustomWebApplicationFactory authFactory)
    {
        _factory = factory;
        _authFactory = authFactory;
    }

    [Fact]
    public async Task Tutor_RequestResponse_RoundTrips()
    {
        var fakeHandler = new FakeAiHandler();
        using var factory = CreateFactoryWithFakeAi(fakeHandler, internalKey: "secret-internal-key-for-tests");

        var lessonId = Guid.NewGuid();
        var request = new TutorRequestDto(
            Message: "How does a while loop terminate?",
            History: [new TutorHistoryMessageDto("user", "What is a loop?")],
            WeakTopics: ["Loops & Iteration"],
            LessonId: lessonId,
            Language: "python");

        using var scope = factory.Services.CreateScope();
        var ai = scope.ServiceProvider.GetRequiredService<IAiService>();
        var response = await ai.AskTutorAsync(request);

        response.Answer.Should().NotBeNullOrWhiteSpace();
        response.OutOfScope.Should().BeFalse();
        response.Sources.Should().HaveCount(2);

        fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/tutor/ask");
        var captured = fakeHandler.CapturedRequests.Single(r => r.Path == "/tutor/ask");
        using var doc = JsonDocument.Parse(captured.Body!);
        doc.RootElement.GetProperty("message").GetString().Should().Be("How does a while loop terminate?");
        doc.RootElement.GetProperty("lessonId").GetGuid().Should().Be(lessonId);
        doc.RootElement.GetProperty("language").GetString().Should().Be("python");
        doc.RootElement.GetProperty("weakTopics").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Tutor_OutOfScope_And_Sources_AreParsed()
    {
        var fakeHandler = new FakeAiHandler { ForceOutOfScope = true };
        using var factory = CreateFactoryWithFakeAi(fakeHandler);

        using var scope = factory.Services.CreateScope();
        var ai = scope.ServiceProvider.GetRequiredService<IAiService>();

        var result = await ai.AskTutorAsync(new TutorRequestDto(
            Message: "What is the weather in Cairo?",
            History: [],
            WeakTopics: [],
            LessonId: null,
            Language: "en"));

        result.OutOfScope.Should().BeTrue();
        result.Sources.Should().HaveCount(2);
        result.Sources[0].SourceType.Should().NotBeNullOrWhiteSpace();
        result.Sources[0].SourceId.Should().NotBeNullOrWhiteSpace();
        result.Sources[0].Title.Should().NotBeNullOrWhiteSpace();

        // Health + Indexed Lessons + Index endpoints also parse cleanly
        var health = await ai.CheckHealthAsync();
        health.Ok.Should().BeTrue();

        var lessons = await ai.GetIndexedLessonsAsync();
        lessons.Lessons.Should().NotBeEmpty();

        var indexed = await ai.IndexContentAsync(new IndexContentRequestDto(
            "lesson", Guid.NewGuid().ToString(), "Python variables store values.", new Dictionary<string, string> { ["unit"] = "1" }));
        indexed.ChunksIndexed.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Hint_HintNumber1_And_2_Differ()
    {
        var fakeHandler = new FakeAiHandler();
        using var factory = CreateFactoryWithFakeAi(fakeHandler);

        using var scope = factory.Services.CreateScope();
        var ai = scope.ServiceProvider.GetRequiredService<IAiService>();

        var hint1 = await ai.GetHintAsync(new HintRequestDto("Sum two numbers", "a = int(input())", 1, "python"));
        var hint2 = await ai.GetHintAsync(new HintRequestDto("Sum two numbers", "a = int(input())", 2, "python"));

        hint1.Hint.Should().NotBeNullOrWhiteSpace();
        hint2.Hint.Should().NotBeNullOrWhiteSpace();
        hint1.Hint.Should().NotBe(hint2.Hint);

        // Forced failure -> throws ServiceUnavailableException (503) or degrades cleanly
        fakeHandler.ForceHintFailure = true;
        Func<Task> act = () => ai.GetHintAsync(new HintRequestDto("Sum two numbers", null, 1, "python"));
        var ex = await act.Should().ThrowAsync<ServiceUnavailableException>();
        ex.Which.ErrorCode.Should().Be(ErrorCodes.AiUnavailable);
    }

    [Fact]
    public async Task GenerateQuestions_ReturnsDrafts()
    {
        var fakeHandler = new FakeAiHandler();
        using var factory = CreateFactoryWithFakeAi(fakeHandler);

        using var scope = factory.Services.CreateScope();
        var ai = scope.ServiceProvider.GetRequiredService<IAiService>();

        var drafts = await ai.GenerateQuestionsAsync(new GenerateQuestionsRequestDto(Guid.NewGuid(), 2, "Medium"));
        drafts.Should().HaveCount(2);
        drafts.Should().OnlyContain(q =>
            !string.IsNullOrWhiteSpace(q.QuestionText) &&
            q.Options.Count >= 2 &&
            q.CorrectIndex >= 0 && q.CorrectIndex < q.Options.Count);

        // Code review happy path + forced failure
        var review = await ai.ReviewCodeAsync(new CodeReviewRequestDto("Sum", "python", "print(8)", []));
        review.Feedback.Should().NotBeNullOrWhiteSpace();

        fakeHandler.ForceCodeReviewFailure = true;
        Func<Task> failReview = () => ai.ReviewCodeAsync(new CodeReviewRequestDto("Sum", "python", "print(8)", []));
        (await failReview.Should().ThrowAsync<ServiceUnavailableException>())
            .Which.ErrorCode.Should().Be(ErrorCodes.AiFeedbackUnavailable);
    }

    [Fact]
    public async Task Timeout_Returns503_OrFallback()
    {
        // 1. With BaseUrl configured and timeout triggered -> 503 AI_UNAVAILABLE on tutor / code review
        var timeoutHandler = new FakeAiHandler { SimulateTimeout = true };
        using var timeoutFactory = CreateFactoryWithFakeAi(timeoutHandler, timeoutSeconds: 1);

        var studentId = Guid.NewGuid();
        await using (var s = timeoutFactory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.Users.Add(new User
            {
                Id = studentId,
                FullName = "Timeout Student",
                Email = $"timeout_{studentId:N}@codebac.test",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var client = timeoutFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");

        var tutorResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Help me with loops" });
        tutorResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using (var doc = JsonDocument.Parse(await tutorResp.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AiUnavailable);
        }

        using var reviewScope = timeoutFactory.Services.CreateScope();
        var ai = reviewScope.ServiceProvider.GetRequiredService<IAiService>();
        Func<Task> reviewAct = () => ai.ReviewCodeAsync(new CodeReviewRequestDto("Sum", "python", "print(1)", []));
        (await reviewAct.Should().ThrowAsync<ServiceUnavailableException>())
            .Which.ErrorCode.Should().Be(ErrorCodes.AiFeedbackUnavailable);

        // 2. With AiService:BaseUrl unset -> tutor and hint degrade gracefully (no 503)
        using var offlineScope = _factory.Services.CreateScope();
        var offlineAi = offlineScope.ServiceProvider.GetRequiredService<IAiService>();
        var offlineTutor = await offlineAi.AskTutorAsync(new TutorRequestDto("Help", [], [], null, "ar"));
        offlineTutor.Answer.Should().NotBeNullOrWhiteSpace();
        var offlineHint = await offlineAi.GetHintAsync(new HintRequestDto("Sum", null, 1, "python"));
        offlineHint.IsFallback.Should().BeTrue();
    }

    [Fact]
    public async Task InternalKey_And_CorrelationId_AreSent()
    {
        var fakeHandler = new FakeAiHandler();
        const string secretKey = "super-secret-internal-key-test-value";
        using var factory = CreateFactoryWithFakeAi(fakeHandler, internalKey: secretKey);

        var studentId = Guid.NewGuid();
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.Users.Add(new User
            {
                Id = studentId,
                FullName = "Header Forward Student",
                Email = $"hdr_{studentId:N}@codebac.test",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");

        var correlationId = $"a9-corr-{Guid.NewGuid():N}";
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/tutor")
        {
            Content = JsonContent.Create(new { query = "Explain lists" })
        };
        req.Headers.Add("X-Correlation-Id", correlationId);

        var resp = await client.SendAsync(req);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var captured = fakeHandler.CapturedRequests.Single(r => r.Path == "/tutor/ask");
        captured.InternalKey.Should().Be(secretKey);
        captured.CorrelationId.Should().Be(correlationId);
    }

    [Fact]
    public async Task PhaseA_SmokeTest_RegisterLoginProfileAndTutorAgainstFakeAi()
    {
        var fakeHandler = new FakeAiHandler();
        using var smokeFactory = _authFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "smoke-internal-key",
                    ["AiService:TimeoutSeconds"] = "5"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = fakeHandler);
                });
            });
        });

        var client = smokeFactory.CreateClient();
        var email = $"smoke_{Guid.NewGuid():N}@codebac.test";

        // 1. Register student
        var reg = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Smoke Test Student",
            email,
            password = "SmokePassword123!",
            confirmPassword = "SmokePassword123!"
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);

        // Confirm email via UserManager (dev email stub doesn't expose raw token publicly)
        using (var scope = smokeFactory.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = await um.FindByEmailAsync(email);
            var token = await um.GenerateEmailConfirmationTokenAsync(user!);
            (await um.ConfirmEmailAsync(user!, token)).Succeeded.Should().BeTrue();
        }

        // 2. Login
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email,
            password = "SmokePassword123!"
        });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var auth = await login.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        auth!.AccessToken.Should().NotBeNullOrWhiteSpace();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        // 3. Profile
        var profileResp = await client.GetAsync("/api/v1/users/me");
        profileResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var profile = await profileResp.Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        profile!.Email.Should().Be(email);
        profile.LeaderboardOptIn.Should().BeTrue();

        // 4. Tutor against fake AI
        var tutorResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "What is a variable?" });
        tutorResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var tutor = await tutorResp.Content.ReadFromJsonAsync<TutorResponseDto>(TestJson.Options);
        tutor!.Answer.Should().NotBeNullOrWhiteSpace();
        tutor.Sources.Should().HaveCount(2);
    }

    [Fact]
    public async Task Tutor_ForwardsLessonNameAndSelectedText_AndValidatesLength()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        Guid studentId;
        Guid lessonId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var now = DateTime.UtcNow;
            studentId = Guid.NewGuid();
            db.Users.Add(new User
            {
                Id = studentId,
                Email = $"ai2_{studentId:N}@codebac.test",
                FullName = "AI2 Student",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = now
            });
            var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة AI2", TitleEn = $"AI2 Sub {Guid.NewGuid():N}", CreatedAt = now };
            var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة AI2", TitleEn = "AI2 Unit", OrderIndex = 1, CreatedAt = now };
            var lesson = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = unit.Id,
                TitleAr = "عنوان داخلي",
                TitleEn = "Internal Title",
                AiLessonKey = "تقنيات المعلومات للسلامة [1]: التشفير",
                OrderIndex = 1,
                CreatedAt = now
            };
            db.Subjects.Add(subject);
            db.Units.Add(unit);
            db.Lessons.Add(lesson);
            await db.SaveChangesAsync();
            lessonId = lesson.Id;
        }

        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");

        var okResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "اشرح لي هذه الجملة",
            lessonId,
            selectedText = "التشفير يمنع اعتراض المعلومات",
            language = "ar"
        });
        okResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var captured = fakeHandler.CapturedRequests.Last(r => r.Path == "/tutor/ask");
        using (var doc = JsonDocument.Parse(captured.Body!))
        {
            doc.RootElement.GetProperty("lessonName").GetString().Should().Be("تقنيات المعلومات للسلامة [1]: التشفير");
            doc.RootElement.GetProperty("selectedText").GetString().Should().Be("التشفير يمنع اعتراض المعلومات");
        }

        var tooLongResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "اشرح",
            lessonId,
            selectedText = new string('أ', 1001),
            language = "ar"
        });
        tooLongResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Fallback to TitleAr when AiLessonKey is null/whitespace, and ExerciseId path
        Guid fallbackLessonId;
        Guid exerciseId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var now = DateTime.UtcNow;
            var existingLesson = await db.Lessons.FirstAsync(l => l.Id == lessonId);
            var fallbackLesson = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = existingLesson.UnitId,
                TitleAr = "عنوان الدرس العربي الاحتياطي",
                TitleEn = "Fallback Title",
                AiLessonKey = "   ",
                OrderIndex = 2,
                CreatedAt = now
            };
            var exercise = new Exercise
            {
                Id = Guid.NewGuid(),
                LessonId = lessonId,
                Title = "AI2 Ex",
                Description = "Print 1",
                SolutionCode = "print(1)",
                OrderIndex = 1,
                CreatedAt = now
            };
            db.Lessons.Add(fallbackLesson);
            db.Exercises.Add(exercise);
            await db.SaveChangesAsync();
            fallbackLessonId = fallbackLesson.Id;
            exerciseId = exercise.Id;
        }

        var fallbackResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "سؤال احتياطي",
            lessonId = fallbackLessonId,
            language = "ar"
        });
        fallbackResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var fallbackCaptured = fakeHandler.CapturedRequests.Last(r => r.Path == "/tutor/ask");
        using (var doc = JsonDocument.Parse(fallbackCaptured.Body!))
        {
            doc.RootElement.GetProperty("lessonName").GetString().Should().Be("عنوان الدرس العربي الاحتياطي");
        }

        var exResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "سؤال عن التمرين",
            exerciseId,
            language = "ar"
        });
        exResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var exCaptured = fakeHandler.CapturedRequests.Last(r => r.Path == "/tutor/ask");
        using (var doc = JsonDocument.Parse(exCaptured.Body!))
        {
            doc.RootElement.GetProperty("lessonName").GetString().Should().Be("تقنيات المعلومات للسلامة [1]: التشفير");
        }
    }

    [Theory]
    [InlineData("rate_limit", 1)]
    [InlineData("auth", 1)]
    [InlineData("not_configured", 1)]
    [InlineData("other", 3)]
    public async Task Tutor_PropagatesUpstream503AiReason_RespectsRetryPolicy(string reasonCode, int expectedCalls)
    {
        var callCount = 0;
        var handler = new DelegateAiHandler(_ =>
        {
            Interlocked.Increment(ref callCount);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = JsonContent.Create(new
                {
                    detail = new { code = reasonCode, message = "Upstream error." }
                })
            };
        });

        await using var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "test-internal-key",
                    ["AiService:TimeoutSeconds"] = "5",
                    ["AiService:MaxRetryAttempts"] = "2",
                    ["AiService:RetryDelayMs"] = "10",
                    ["AiService:CircuitBreakerMinimumThroughput"] = "20"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = handler);
                });
            });
        });

        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");

        var resp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new { query = "Help", language = "en" });
        resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AiUnavailable);
        doc.RootElement.GetProperty("aiReason").GetString().Should().Be(reasonCode);
        callCount.Should().Be(expectedCalls);
    }

    [Fact]
    public async Task GenerateQuestions_UsesLongerQuestionGenerationTimeout_InsidePolly()
    {
        var slowHandler = new AsyncDelegateAiHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1500), ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    questions = new[]
                    {
                        new
                        {
                            questionText = "What is Python?",
                            difficulty = "Easy",
                            options = new[] { "A language", "A car" },
                            correctIndex = 0,
                            explanation = "Python is a programming language."
                        }
                    }
                })
            };
        });

        await using var app = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "test-internal-key",
                    ["AiService:TimeoutSeconds"] = "1",
                    ["AiService:QuestionGenerationTimeoutSeconds"] = "5",
                    ["AiService:MaxRetryAttempts"] = "0"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = slowHandler);
                });
            });
        });

        using var scope = app.Services.CreateScope();
        var ai = scope.ServiceProvider.GetRequiredService<IAiService>();
        var result = await ai.GenerateQuestionsAsync(new GenerateQuestionsRequestDto(Guid.NewGuid(), 1, "Easy"));
        result.Should().ContainSingle();
    }

    private sealed class DelegateAiHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class AsyncDelegateAiHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CreateFactoryWithFakeAi(
        FakeAiHandler handler,
        string internalKey = "test-internal-key",
        int timeoutSeconds = 10)
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = internalKey,
                    ["AiService:TimeoutSeconds"] = timeoutSeconds.ToString()
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = handler);
                });
            });
        });
    }
}

