using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class TutorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public TutorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Sources_ArePersisted()
    {
        var handler = new RecordingAiHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {
                  "answer": "A loop repeats a block of code while a condition holds.",
                  "outOfScope": false,
                  "sources": [
                    { "sourceType": "lesson", "sourceId": "lesson-loops-1", "title": "Python Loops" },
                    { "sourceType": "glossary", "sourceId": "term-loop", "title": "Loop Definition" }
                  ]
                }
                """,
                Encoding.UTF8,
                "application/json")
        });

        using var customFactory = CreateFactoryWithAiHandler(handler);
        var (studentId, lesson) = await SeedStudentAndLessonAsync(customFactory);
        var client = CreateAuthClient(customFactory, studentId);

        var resp = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("How does a while loop work?", lesson.Id, "en"));

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<TutorResponseDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.OutOfScope.Should().BeFalse();
        dto.Sources.Should().HaveCount(2);
        dto.Citations.Should().Equal("Python Loops", "Loop Definition");

        using var scope = customFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var saved = await db.AiInteractions
            .AsNoTracking()
            .SingleAsync(i => i.StudentId == studentId && i.LessonId == lesson.Id);

        saved.OutOfScope.Should().BeFalse();
        saved.SourcesJson.Should().NotBeNullOrWhiteSpace();
        var persistedSources = JsonSerializer.Deserialize<List<TutorSourceDto>>(saved.SourcesJson!, CodeBacJsonOptions.Default);
        persistedSources.Should().HaveCount(2);
        persistedSources![0].SourceId.Should().Be("lesson-loops-1");
        persistedSources[1].SourceType.Should().Be("glossary");
    }

    [Fact]
    public async Task OutOfScope_IsHandled()
    {
        var handler = new RecordingAiHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {
                  "answer": "This topic is outside the Secondary 1 Python curriculum.",
                  "outOfScope": true,
                  "sources": []
                }
                """,
                Encoding.UTF8,
                "application/json")
        });

        using var customFactory = CreateFactoryWithAiHandler(handler);
        var (studentId, lesson) = await SeedStudentAndLessonAsync(customFactory);
        var client = CreateAuthClient(customFactory, studentId);

        var resp = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("Who won the 1998 World Cup?", lesson.Id, "en"));

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<TutorResponseDto>(TestJson.Options);
        dto!.OutOfScope.Should().BeTrue();
        dto.Sources.Should().BeEmpty();

        using var scope = customFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var saved = await db.AiInteractions
            .AsNoTracking()
            .SingleAsync(i => i.StudentId == studentId);

        saved.OutOfScope.Should().BeTrue();
        saved.SourcesJson.Should().BeNull();
    }

    [Fact]
    public async Task Timeout_Returns503()
    {
        var handler = new RecordingAiHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var customFactory = CreateFactoryWithAiHandler(handler, timeoutSeconds: 1);
        var (studentId, lesson) = await SeedStudentAndLessonAsync(customFactory);
        var client = CreateAuthClient(customFactory, studentId);

        var resp = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("Explain recursion", lesson.Id));

        resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.AiUnavailable);

        // Failed call does not persist a broken interaction
        using (var scope = customFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (await db.AiInteractions.CountAsync(i => i.StudentId == studentId)).Should().Be(0);
        }

        // Core learning flows stay alive while AI is unavailable
        var lessonResp = await client.GetAsync($"/api/v1/lessons/{lesson.Id}");
        lessonResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task History_IsIncluded()
    {
        var callCount = 0;
        var handler = new RecordingAiHttpHandler(_ =>
        {
            callCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""
                    {
                      "answer": "Tutor reply #{{callCount}}",
                      "outOfScope": false,
                      "sources": []
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var customFactory = CreateFactoryWithAiHandler(handler);
        var (studentId, lesson) = await SeedStudentAndLessonAsync(customFactory, seedWeakTopic: true);
        var client = CreateAuthClient(customFactory, studentId);

        // Seed an internal hint interaction on the same lesson — it must NOT leak into tutor history
        using (var hintScope = customFactory.Services.CreateScope())
        {
            var db = hintScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.AiInteractions.Add(new AiInteraction
            {
                StudentId = studentId,
                LessonId = lesson.Id,
                InteractionType = AiInteractionType.Hint,
                Prompt = $"HINT_REQUEST:{Guid.NewGuid()}",
                Response = "Internal exercise hint",
                CreatedAt = DateTime.UtcNow.AddMinutes(-2)
            });
            await db.SaveChangesAsync();
        }

        // Turn 1
        var r1 = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("What is a variable?", lesson.Id, "en"));
        r1.StatusCode.Should().Be(HttpStatusCode.OK);

        // Turn 2
        var r2 = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("Give me a Python example", lesson.Id, "en"));
        r2.StatusCode.Should().Be(HttpStatusCode.OK);

        handler.TutorRequests.Should().HaveCount(2);

        using var doc = JsonDocument.Parse(handler.TutorRequests[1].Body);
        var root = doc.RootElement;
        root.GetProperty("message").GetString().Should().Be("Give me a Python example");
        root.GetProperty("lessonId").GetGuid().Should().Be(lesson.Id);
        root.GetProperty("language").GetString().Should().Be("en");

        var weakTopics = root.GetProperty("weakTopics").EnumerateArray().Select(e => e.GetString()).ToList();
        weakTopics.Should().Contain(lesson.TitleEn);

        var history = root.GetProperty("history").EnumerateArray().ToList();
        history.Should().HaveCount(2);
        history[0].GetProperty("role").GetString().Should().Be("user");
        history[0].GetProperty("content").GetString().Should().Be("What is a variable?");
        history[1].GetProperty("role").GetString().Should().Be("assistant");
        history[1].GetProperty("content").GetString().Should().Be("Tutor reply #1");
    }

    [Fact]
    public async Task NoPii_IsSent()
    {
        const string piiEmail = "sensitive.student.pii@codebac.test";
        const string piiName = "Ahmed Sensitive FullName";

        var handler = new RecordingAiHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"answer":"Clean response","outOfScope":false,"sources":[]}""",
                Encoding.UTF8,
                "application/json")
        });

        using var customFactory = CreateFactoryWithAiHandler(handler);
        var (studentId, lesson) = await SeedStudentAndLessonAsync(customFactory, email: piiEmail, fullName: piiName);
        var client = CreateAuthClient(customFactory, studentId);

        var resp = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("Explain if statements", lesson.Id, "ar"));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        handler.TutorRequests.Should().ContainSingle();
        var outbound = handler.TutorRequests[0];
        var outboundBody = outbound.Body;
        var outboundHeaders = outbound.Headers;
        var outboundUri = outbound.Uri;

        outboundBody.Should().NotContain(piiEmail);
        outboundBody.Should().NotContain(piiName);
        outboundBody.Should().NotContain(studentId.ToString());
        outboundUri.Should().NotContain(piiEmail);
        outboundUri.Should().NotContain(piiName);
        outboundUri.Should().NotContain(studentId.ToString());

        outboundHeaders.Should().NotContainKey("Authorization");
        string.Join(" ", outboundHeaders.Values.SelectMany(v => v)).Should().NotContain(piiEmail);
        string.Join(" ", outboundHeaders.Values.SelectMany(v => v)).Should().NotContain(piiName);
        string.Join(" ", outboundHeaders.Values.SelectMany(v => v)).Should().NotContain(studentId.ToString());
    }

    [Fact]
    public async Task Validation_And_DefaultLanguage_And_DeletedLesson()
    {
        var handler = new RecordingAiHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"answer":"Arabic default answer","outOfScope":false,"sources":[]}""",
                Encoding.UTF8,
                "application/json")
        });

        using var customFactory = CreateFactoryWithAiHandler(handler);
        var (studentId, lesson) = await SeedStudentAndLessonAsync(customFactory);

        Guid deletedLessonId;
        using (var scope = customFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var deletedLesson = new Lesson
            {
                UnitId = lesson.UnitId,
                TitleAr = "درس محذوف",
                TitleEn = "Deleted Lesson",
                OrderIndex = 2,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };
            db.Lessons.Add(deletedLesson);
            await db.SaveChangesAsync();
            deletedLessonId = deletedLesson.Id;
        }

        var client = CreateAuthClient(customFactory, studentId);

        // Invalid language returns 400 VALIDATION_ERROR without calling codebac-ai
        var badLangResp = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("Explain loops", lesson.Id, "fr"));
        badLangResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var badLangBody = await badLangResp.Content.ReadAsStringAsync();
        badLangBody.Should().Contain(ErrorCodes.ValidationError);
        badLangBody.Should().Contain("language");
        handler.TutorRequests.Should().BeEmpty();

        // Missing or soft-deleted lessonId returns 404 without calling codebac-ai
        (await client.PostAsJsonAsync("/api/v1/ai/tutor", new TutorQueryRequest("Explain", Guid.NewGuid())))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/api/v1/ai/tutor", new TutorQueryRequest("Explain", deletedLessonId)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        handler.TutorRequests.Should().BeEmpty();

        // Omitted language defaults to "ar" in outbound request
        var defaultLangResp = await client.PostAsJsonAsync(
            "/api/v1/ai/tutor",
            new TutorQueryRequest("اشرح الحلقات", lesson.Id));
        defaultLangResp.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.TutorRequests.Should().ContainSingle();
        using var doc = JsonDocument.Parse(handler.TutorRequests[0].Body);
        doc.RootElement.GetProperty("language").GetString().Should().Be("ar");
    }

    private static HttpClient CreateAuthClient(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        Guid userId,
        string role = "student")
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CreateFactoryWithAiHandler(
        RecordingAiHttpHandler handler,
        int timeoutSeconds = 10) =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "http://codebac-ai.test",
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

    private static async Task<(Guid StudentId, Lesson Lesson)> SeedStudentAndLessonAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        string? email = null,
        string? fullName = null,
        bool seedWeakTopic = false)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = email ?? $"d2_{studentId:N}@codebac.test",
            Role = UserRole.Student,
            FullName = fullName ?? $"D2 Student {studentId:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            LeaderboardOptIn = true,
            CreatedAt = DateTime.UtcNow
        });

        var subject = new Subject { TitleAr = "مادة D2", TitleEn = $"D2 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { SubjectId = subject.Id, TitleAr = "وحدة D2", TitleEn = "D2 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { UnitId = unit.Id, TitleAr = "درس D2", TitleEn = $"D2 Loops {Guid.NewGuid():N}", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);

        if (seedWeakTopic)
        {
            var quiz = new Quiz { LessonId = lesson.Id, Title = "D2 Quiz", MaxAttempts = 3, ScorePolicy = "Highest", CreatedAt = DateTime.UtcNow };
            db.Quizzes.Add(quiz);
            var attempt = new QuizAttempt
            {
                StudentId = studentId,
                QuizId = quiz.Id,
                AttemptNumber = 1,
                MaxScore = 25,
                Score = 0,
                Status = QuizAttemptStatus.Submitted,
                StartedAt = DateTime.UtcNow.AddMinutes(-5),
                SubmittedAt = DateTime.UtcNow
            };
            db.QuizAttempts.Add(attempt);

            for (var i = 0; i < 5; i++)
            {
                var q = new Question
                {
                    LessonId = lesson.Id,
                    QuestionText = $"D2 Weak Q{i + 1}",
                    QuestionType = "MultipleChoice",
                    Difficulty = "Easy",
                    CreatedAt = DateTime.UtcNow
                };
                var wrong = new AnswerOption { OptionText = "Wrong", IsCorrect = false, CreatedAt = DateTime.UtcNow };
                q.Options.Add(new AnswerOption { OptionText = "Right", IsCorrect = true, CreatedAt = DateTime.UtcNow });
                q.Options.Add(wrong);
                db.Questions.Add(q);
                db.QuizAnswers.Add(new QuizAnswer
                {
                    AttemptId = attempt.Id,
                    QuestionId = q.Id,
                    SelectedOptionId = wrong.Id,
                    IsCorrect = false
                });
            }
        }

        await db.SaveChangesAsync();
        return (studentId, lesson);
    }

    private sealed record CapturedTutorRequest(
        string Uri,
        string Body,
        Dictionary<string, IEnumerable<string>> Headers);

    private sealed class RecordingAiHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        private readonly object _gate = new();
        private readonly List<CapturedTutorRequest> _tutorRequests = [];

        public RecordingAiHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            : this((req, _) => Task.FromResult(responder(req)))
        {
        }

        public RecordingAiHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public IReadOnlyList<CapturedTutorRequest> TutorRequests
        {
            get
            {
                lock (_gate)
                {
                    return _tutorRequests.ToList();
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Ignore unrelated background worker sweeps (e.g., AiFeedbackWorker /internal/code-review)
            if (request.RequestUri?.AbsolutePath.EndsWith("/tutor/ask", StringComparison.OrdinalIgnoreCase) != true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"feedback":"ok"}""", Encoding.UTF8, "application/json")
                };
            }

            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;
            var uri = request.RequestUri?.ToString() ?? string.Empty;
            var headers = request.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);

            lock (_gate)
            {
                _tutorRequests.Add(new CapturedTutorRequest(uri, body, headers));
            }

            return await _responder(request, cancellationToken);
        }
    }
}
