using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.IntegrationTests.Fakes;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class SolverTests : IClassFixture<TestWebApplicationFactory>
{
    private const string ReferenceSolution = "x = int(input())\ny = int(input())\nprint(x * y + 7)";

    private readonly TestWebApplicationFactory _factory;

    public SolverTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SocraticAnswer()
    {
        var fakeHandler = new FakeAiHandler();
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (studentId, email, lessonId, exerciseId) = await SeedStudentAndExerciseAsync(app);
        var client = CreateStudentClient(app, studentId, email);

        // 1. Valid solver-mode request through existing POST /api/v1/ai/tutor endpoint
        var resp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Help me solve this step by step",
            exerciseId,
            language = "en",
            mode = "solver"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var rawResponse = await resp.Content.ReadAsStringAsync();
        using (var respDoc = JsonDocument.Parse(rawResponse))
        {
            respDoc.RootElement.GetProperty("mode").GetString().Should().Be("solver");
            var answer = respDoc.RootElement.GetProperty("answer").GetString();
            answer.Should().Contain("Step 1");
            answer.Should().Contain("?");
            answer.Should().NotContain(ReferenceSolution);
            respDoc.RootElement.GetProperty("sources").GetArrayLength().Should().Be(2);
        }

        // Verify outbound /tutor/ask contract carries solver mode, allowFullSolution=false, lessonId, and no PII
        var captured = fakeHandler.CapturedRequests.Should().ContainSingle(r =>
            r.Method == HttpMethod.Post && r.Path == "/tutor/ask").Subject;
        captured.Body.Should().NotContain(email);
        captured.Body.Should().NotContain("D6 Student");
        captured.Body.Should().NotContain(ReferenceSolution);

        using (var reqDoc = JsonDocument.Parse(captured.Body!))
        {
            reqDoc.RootElement.GetProperty("mode").GetString().Should().Be("solver");
            reqDoc.RootElement.GetProperty("allowFullSolution").GetBoolean().Should().BeFalse();
            reqDoc.RootElement.GetProperty("lessonId").GetGuid().Should().Be(lessonId);
            reqDoc.RootElement.GetProperty("language").GetString().Should().Be("en");
        }

        // Interaction is persisted with lessonId derived from the exercise
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var saved = await db.AiInteractions.AsNoTracking()
                .SingleAsync(i => i.StudentId == studentId);
            saved.LessonId.Should().Be(lessonId);
            saved.Response.Should().Contain("Step 1");
        }

        // 2. Invalid mode returns 400 VALIDATION_ERROR without calling AI
        var badMode = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Help",
            mode = "full-answer-cheat"
        });
        badMode.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await badMode.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.ValidationError);

        // 3. Unknown exerciseId returns 404 NotFound without calling AI
        var missingEx = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Help",
            mode = "solver",
            exerciseId = Guid.NewGuid()
        });
        missingEx.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task NoFullSolutionBeforeAttempt()
    {
        // Simulate an upstream AI response that attempts to leak the full solution code
        var leakedAnswer = $"Here is the complete solution:\n```python\n{ReferenceSolution}\n```";
        var fakeHandler = new FakeAiHandler
        {
            RawTutorAnswerOverride = leakedAnswer
        };
        await using var app = CreateFactoryWithFakeAi(fakeHandler);

        var (studentId, email, _, exerciseId) = await SeedStudentAndExerciseAsync(app);
        var client = CreateStudentClient(app, studentId, email);

        // 1. Before any attempt -> full solution MUST be blocked and replaced with Socratic guidance
        var beforeResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Just give me the full solution code",
            exerciseId,
            language = "en",
            mode = "solver"
        });

        beforeResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var beforeBody = await beforeResp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(beforeBody))
        {
            doc.RootElement.GetProperty("mode").GetString().Should().Be("solver");
            var answer = doc.RootElement.GetProperty("answer").GetString()!;
            answer.Should().NotContain("print(x * y + 7)", "full solution must never be revealed before an attempt");
            answer.Should().NotContain("```", "fenced full solution code blocks must be stripped before an attempt");
            answer.Should().Contain("?");
        }

        var beforeReq = fakeHandler.CapturedRequests.Last(r => r.Path == "/tutor/ask");
        using (var reqDoc = JsonDocument.Parse(beforeReq.Body!))
        {
            reqDoc.RootElement.GetProperty("mode").GetString().Should().Be("solver");
            reqDoc.RootElement.GetProperty("allowFullSolution").GetBoolean().Should().BeFalse();
        }

        // Persisted history must also NOT contain the leaked solution
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var saved = await db.AiInteractions.AsNoTracking()
                .SingleAsync(i => i.StudentId == studentId);
            saved.Response.Should().NotContain("print(x * y + 7)");
            saved.Response.Should().NotContain("```");

            // Now record a solved attempt so the solution is unlocked
            db.ExerciseSubmissions.Add(new ExerciseSubmission
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                ExerciseId = exerciseId,
                SubmittedCode = ReferenceSolution,
                Status = SubmissionStatus.Completed,
                AttemptNumber = 1,
                IsCorrect = true,
                SubmittedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // 2. After solving the exercise -> allowFullSolution becomes true and full walkthrough is allowed
        var afterResp = await client.PostAsJsonAsync("/api/v1/ai/tutor", new
        {
            query = "Walk me through the full solution now",
            exerciseId,
            language = "en",
            mode = "solver"
        });

        afterResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterBody = await afterResp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(afterBody))
        {
            doc.RootElement.GetProperty("mode").GetString().Should().Be("solver");
            doc.RootElement.GetProperty("answer").GetString().Should().Contain("print(x * y + 7)");
        }

        var afterReq = fakeHandler.CapturedRequests.Last(r => r.Path == "/tutor/ask");
        using (var reqDoc = JsonDocument.Parse(afterReq.Body!))
        {
            reqDoc.RootElement.GetProperty("allowFullSolution").GetBoolean().Should().BeTrue();
        }
    }

    private WebApplicationFactory<Program> CreateFactoryWithFakeAi(FakeAiHandler handler)
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["AiService:InternalKey"] = "d6-internal-key",
                    ["AiService:TimeoutSeconds"] = "5"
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

    private static HttpClient CreateStudentClient(WebApplicationFactory<Program> app, Guid studentId, string email)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");
        client.DefaultRequestHeaders.Add("X-Test-Email", email);
        return client;
    }

    private static async Task<(Guid StudentId, string Email, Guid LessonId, Guid ExerciseId)> SeedStudentAndExerciseAsync(
        WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        var email = $"d6_{studentId:N}@codebac.test";
        db.Users.Add(new User
        {
            Id = studentId,
            Email = email,
            FullName = "D6 Student",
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

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة D6", TitleEn = $"D6 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة D6", TitleEn = "D6 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس D6", TitleEn = "D6 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "D6 Multiply and Add",
            Description = "Read x and y, then print x * y + 7.",
            StarterCode = "x = int(input())\ny = int(input())",
            SolutionCode = ReferenceSolution,
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        await db.SaveChangesAsync();

        return (studentId, email, lesson.Id, exercise.Id);
    }
}

