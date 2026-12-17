using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ResourceDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ResourceDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_Updates()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("resource").Should().BeOfType<ResourceDescriptor>();
        var descriptor = registry.Resolve("resources");

        var (lesson1, lesson2, deletedLesson) = await SeedLessonsAsync(db);
        var now = DateTime.UtcNow;

        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = lesson1.Id,
            resourceType = "video",
            url = "https://example.com/python-loops",
            title = "Loops Walkthrough"
        }), now);
        await db.SaveChangesAsync();

        var created = await db.LearningResources.AsNoTracking().SingleAsync(r => r.Id == id);
        created.LessonId.Should().Be(lesson1.Id);
        created.ResourceType.Should().Be("video");
        created.Url.Should().Be("https://example.com/python-loops");
        created.Title.Should().Be("Loops Walkthrough");

        // Deleted lesson rejected with NotFoundException
        Func<Task> badLesson = () => descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = deletedLesson.Id,
            resourceType = "pdf",
            url = "https://example.com/guide.pdf"
        }), now);
        await badLesson.Should().ThrowAsync<NotFoundException>();

        // Update reassigns lessonId and clears nullable title
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            lessonId = lesson2.Id,
            url = "https://example.com/updated-guide",
            title = (string?)null
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.LearningResources.AsNoTracking().SingleAsync(r => r.Id == id);
        updated.LessonId.Should().Be(lesson2.Id);
        updated.ResourceType.Should().Be("video");
        updated.Url.Should().Be("https://example.com/updated-guide");
        updated.Title.Should().BeNull();
    }

    [Fact]
    public void InvalidUrlOrMissingField_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("resource");
        var lessonId = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { lessonId, resourceType = "video" }), // missing url
            JsonSerializer.Serialize(new { lessonId, resourceType = "video", url = "/relative/path" }), // not absolute
            JsonSerializer.Serialize(new { lessonId, resourceType = "video", url = "javascript:alert(1)" }), // non-http scheme
            JsonSerializer.Serialize(new { lessonId, resourceType = " ", url = "https://example.com" }),
            JsonSerializer.Serialize(new { lessonId, resourceType = "video", url = "https://example.com", unknown = 1 })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
        }
    }

    private static async Task<(Lesson L1, Lesson L2, Lesson Deleted)> SeedLessonsAsync(CodeBacDbContext db)
    {
        var sub = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"R Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = sub.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var l1 = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د1", TitleEn = "L1", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var l2 = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د2", TitleEn = "L2", OrderIndex = 2, CreatedAt = DateTime.UtcNow };
        var del = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "محذوف", TitleEn = "Del", OrderIndex = 3, IsDeleted = true, DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(sub);
        db.Units.Add(unit);
        db.Lessons.AddRange(l1, l2, del);
        await db.SaveChangesAsync();
        return (l1, l2, del);
    }
}

