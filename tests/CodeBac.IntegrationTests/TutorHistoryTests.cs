using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Ai;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class TutorHistoryTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public TutorHistoryTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OwnOnly()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentA = await SeedStudentAsync(db);
        var studentB = await SeedStudentAsync(db);
        var lesson = await SeedLessonAsync(db);

        var sourcesJson = JsonSerializer.Serialize(
            new[] { new TutorSourceDto("lesson", "lesson-1", "Intro to Python") },
            CodeBacJsonOptions.Default);

        var aInteraction = new AiInteraction
        {
            StudentId = studentA,
            LessonId = lesson.Id,
            Prompt = "What is a variable?",
            Response = "A variable names a value in memory.",
            SourcesJson = sourcesJson,
            OutOfScope = false,
            CreatedAt = DateTime.UtcNow.AddMinutes(-2)
        };
        var bInteraction = new AiInteraction
        {
            StudentId = studentB,
            LessonId = lesson.Id,
            Prompt = "STUDENT_B_PRIVATE_QUESTION",
            Response = "STUDENT_B_PRIVATE_ANSWER",
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        };
        db.AiInteractions.AddRange(aInteraction, bInteraction);
        await db.SaveChangesAsync();

        var clientA = _factory.CreateAuthenticatedClient(studentA);
        var resp = await clientA.GetAsync("/api/v1/ai/tutor/history");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var raw = await resp.Content.ReadAsStringAsync();
        raw.Should().NotContain("STUDENT_B_PRIVATE_QUESTION");
        raw.Should().NotContain("STUDENT_B_PRIVATE_ANSWER");

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<TutorHistoryItemDto>>(TestJson.Options);
        page.Should().NotBeNull();
        page!.Items.Should().ContainSingle(i => i.InteractionId == aInteraction.Id);
        page.Items[0].Prompt.Should().Be("What is a variable?");
        page.Items[0].Response.Should().Be("A variable names a value in memory.");
        page.Items[0].Sources.Should().ContainSingle(s => s.SourceId == "lesson-1");
        page.Items[0].OutOfScope.Should().BeFalse();

        // Non-student roles cannot access student tutor history
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "parent");
        (await parentClient.GetAsync("/api/v1/ai/tutor/history"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task LessonFilter()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var lessonA = await SeedLessonAsync(db);
        var lessonB = await SeedLessonAsync(db);

        var interactionA = new AiInteraction
        {
            StudentId = studentId,
            LessonId = lessonA.Id,
            Prompt = "Question on lesson A",
            Response = "Answer A",
            CreatedAt = DateTime.UtcNow.AddMinutes(-3)
        };
        var interactionB = new AiInteraction
        {
            StudentId = studentId,
            LessonId = lessonB.Id,
            Prompt = "Question on lesson B",
            Response = "Answer B",
            CreatedAt = DateTime.UtcNow.AddMinutes(-2)
        };
        var generalInteraction = new AiInteraction
        {
            StudentId = studentId,
            LessonId = null,
            Prompt = "General question",
            Response = "General answer",
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        };
        db.AiInteractions.AddRange(interactionA, interactionB, generalInteraction);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync($"/api/v1/ai/tutor/history?lessonId={lessonA.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<TutorHistoryItemDto>>(TestJson.Options);
        page!.TotalCount.Should().Be(1);
        page.Items.Should().ContainSingle(i => i.InteractionId == interactionA.Id && i.LessonId == lessonA.Id);
    }

    [Fact]
    public async Task Pagination()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var baseTime = DateTime.UtcNow.AddMinutes(-10);

        for (var i = 1; i <= 5; i++)
        {
            db.AiInteractions.Add(new AiInteraction
            {
                StudentId = studentId,
                Prompt = $"Turn {i}",
                Response = $"Reply {i}",
                CreatedAt = baseTime.AddMinutes(i)
            });
        }
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        // Newest first: page 1 (size 2) -> Turn 5, Turn 4
        var p1Resp = await client.GetAsync("/api/v1/ai/tutor/history?page=1&pageSize=2");
        p1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var p1 = await p1Resp.Content.ReadFromJsonAsync<PagedResult<TutorHistoryItemDto>>(TestJson.Options);
        p1!.TotalCount.Should().Be(5);
        p1.TotalPages.Should().Be(3);
        p1.HasNextPage.Should().BeTrue();
        p1.Items.Select(x => x.Prompt).Should().Equal("Turn 5", "Turn 4");

        // Page 2 (size 2) -> Turn 3, Turn 2
        var p2 = await (await client.GetAsync("/api/v1/ai/tutor/history?page=2&pageSize=2"))
            .Content.ReadFromJsonAsync<PagedResult<TutorHistoryItemDto>>(TestJson.Options);
        p2!.Items.Select(x => x.Prompt).Should().Equal("Turn 3", "Turn 2");

        // Pagination caps enforced
        (await client.GetAsync("/api/v1/ai/tutor/history?page=1&pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/ai/tutor/history?page=0&pageSize=10"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task NoInternalPromptLeak()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        const string studentEmail = "private.history.pii@codebac.test";
        const string studentName = "Private History Student";
        var studentId = await SeedStudentAsync(db, studentEmail, studentName);
        var lesson = await SeedLessonAsync(db);

        db.AiInteractions.AddRange(
            new AiInteraction
            {
                StudentId = studentId,
                LessonId = lesson.Id,
                InteractionType = AiInteractionType.Hint,
                Prompt = $"HINT_REQUEST:{Guid.NewGuid()}",
                Response = "INTERNAL_HINT_TEXT_SHOULD_NOT_APPEAR",
                CreatedAt = DateTime.UtcNow.AddMinutes(-2)
            },
            new AiInteraction
            {
                StudentId = studentId,
                LessonId = lesson.Id,
                Prompt = "Explain for loops",
                Response = "A for loop iterates over a sequence.",
                CreatedAt = DateTime.UtcNow.AddMinutes(-1)
            });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/ai/tutor/history");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var raw = await resp.Content.ReadAsStringAsync();
        raw.Should().NotContain("HINT_REQUEST:");
        raw.Should().NotContain("INTERNAL_HINT_TEXT_SHOULD_NOT_APPEAR");
        raw.Should().NotContain(studentEmail);
        raw.Should().NotContain(studentName);
        raw.Should().NotContain(studentId.ToString());

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<TutorHistoryItemDto>>(TestJson.Options);
        page!.TotalCount.Should().Be(1);
        page.Items.Should().ContainSingle(i => i.Prompt == "Explain for loops");
    }

    private static async Task<Guid> SeedStudentAsync(
        CodeBacDbContext db,
        string? email = null,
        string? fullName = null)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = email ?? $"c8_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = fullName ?? $"C8 Student {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Lesson> SeedLessonAsync(CodeBacDbContext db)
    {
        var subject = new Subject { TitleAr = "مادة C8", TitleEn = $"C8 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { SubjectId = subject.Id, TitleAr = "وحدة C8", TitleEn = "C8 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { UnitId = unit.Id, TitleAr = "درس C8", TitleEn = "C8 Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }
}

