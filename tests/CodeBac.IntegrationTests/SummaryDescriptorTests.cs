using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SummaryDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SummaryDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_Updates()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("summary").Should().BeOfType<SummaryDescriptor>();
        var descriptor = registry.Resolve("summaries");

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"S Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "L", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = lesson.Id,
            scope = "Lesson",
            content = "Key takeaways for this lesson."
        }), now);
        await db.SaveChangesAsync();

        var created = await db.Summaries.AsNoTracking().SingleAsync(s => s.Id == id);
        created.LessonId.Should().Be(lesson.Id);
        created.Scope.Should().Be(SummaryScope.Lesson);
        created.Content.Should().Be("Key takeaways for this lesson.");

        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            scope = "Unit",
            content = "Expanded unit summary."
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Summaries.AsNoTracking().SingleAsync(s => s.Id == id);
        updated.Scope.Should().Be(SummaryScope.Unit);
        updated.Content.Should().Be("Expanded unit summary.");

        // Soft-deleted summary throws NotFoundException on update
        var toDelete = await db.Summaries.SingleAsync(s => s.Id == id);
        toDelete.IsDeleted = true;
        toDelete.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        Func<Task> deletedUpdate = () => descriptor.UpdateFromSnapshotAsync(
            db, id, JsonSerializer.Serialize(new { content = "Nope" }), now);
        await deletedUpdate.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public void InvalidScopeOrMissingField_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("summary");
        var lessonId = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { lessonId, content = "Text" }), // missing scope
            JsonSerializer.Serialize(new { lessonId, scope = "Chapter", content = "Text" }), // invalid enum
            JsonSerializer.Serialize(new { lessonId, scope = "0", content = "Text" }), // numeric enum string rejected
            JsonSerializer.Serialize(new { lessonId, scope = "Lesson", content = " " }),
            JsonSerializer.Serialize(new { lessonId, scope = "Lesson", content = "Text", extra = "nope" })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
        }
    }
}

