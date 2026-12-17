using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class RecommendationEndpointTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public RecommendationEndpointTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EmptyState()
    {
        Guid studentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/recommendations");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<RecommendationDto>>(TestJson.Options);
        page.Should().NotBeNull();
        page!.Items.Should().BeEmpty();
        page.TotalCount.Should().Be(0);

        // Pagination caps enforced
        (await client.GetAsync("/api/v1/recommendations?page=1&pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/recommendations?page=0&pageSize=10"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task NewestFirst()
    {
        Guid studentId;
        Lesson olderLesson;
        Lesson newerLesson;
        Lesson deletedLesson;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);
            olderLesson = await SeedLessonAsync(db, "Older Lesson");
            newerLesson = await SeedLessonAsync(db, "Newer Lesson");
            deletedLesson = await SeedLessonAsync(db, "Deleted Lesson", softDeleted: true);

            var now = DateTime.UtcNow;
            db.LearningRecommendations.AddRange(
                new LearningRecommendation
                {
                    StudentId = studentId,
                    LessonId = olderLesson.Id,
                    Reason = "WEAK_TOPIC: older",
                    CreatedAt = now.AddMinutes(-10)
                },
                new LearningRecommendation
                {
                    StudentId = studentId,
                    LessonId = newerLesson.Id,
                    Reason = "WEAK_TOPIC: newer",
                    CreatedAt = now.AddMinutes(-1)
                },
                new LearningRecommendation
                {
                    StudentId = studentId,
                    LessonId = deletedLesson.Id,
                    Reason = "WEAK_TOPIC: deleted",
                    CreatedAt = now
                });
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/recommendations");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<RecommendationDto>>(TestJson.Options);
        page.Should().NotBeNull();
        page!.TotalCount.Should().Be(2, "soft-deleted lessons must be excluded");
        page.Items.Select(r => r.LessonId).Should().Equal(newerLesson.Id, olderLesson.Id);
        page.Items[0].Reason.Should().Be("WEAK_TOPIC: newer");
        page.Items[0].LessonTitleEn.Should().Be("Newer Lesson");
    }

    [Fact]
    public async Task Ownership()
    {
        Guid studentA;
        Guid studentB;
        Lesson lessonA;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentA = await SeedStudentAsync(db);
            studentB = await SeedStudentAsync(db);
            lessonA = await SeedLessonAsync(db, "Student A Lesson");
            var lessonB = await SeedLessonAsync(db, "Student B Lesson");

            db.LearningRecommendations.AddRange(
                new LearningRecommendation
                {
                    StudentId = studentA,
                    LessonId = lessonA.Id,
                    Reason = "ONLY_FOR_STUDENT_A",
                    CreatedAt = DateTime.UtcNow
                },
                new LearningRecommendation
                {
                    StudentId = studentB,
                    LessonId = lessonB.Id,
                    Reason = "ONLY_FOR_STUDENT_B",
                    CreatedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
        }

        var clientA = _factory.CreateAuthenticatedClient(studentA);
        var respA = await clientA.GetAsync("/api/v1/recommendations");
        respA.StatusCode.Should().Be(HttpStatusCode.OK);
        var rawA = await respA.Content.ReadAsStringAsync();
        rawA.Should().Contain("ONLY_FOR_STUDENT_A");
        rawA.Should().NotContain("ONLY_FOR_STUDENT_B");

        var pageA = await respA.Content.ReadFromJsonAsync<PagedResult<RecommendationDto>>(TestJson.Options);
        pageA!.Items.Should().ContainSingle(r => r.LessonId == lessonA.Id);

        // Non-student roles cannot call student recommendations endpoint
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "parent");
        (await parentClient.GetAsync("/api/v1/recommendations"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c9_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C9 Student {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Lesson> SeedLessonAsync(CodeBacDbContext db, string titleEn, bool softDeleted = false)
    {
        var subject = new Subject { TitleAr = "مادة C9", TitleEn = $"C9 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { SubjectId = subject.Id, TitleAr = "وحدة C9", TitleEn = "C9 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = $"درس {titleEn}",
            TitleEn = titleEn,
            OrderIndex = 1,
            IsDeleted = softDeleted,
            DeletedAt = softDeleted ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }
}

