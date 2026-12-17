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

public class ExerciseDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ExerciseDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_UpdatesTestCases()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("exercise").Should().BeOfType<ExerciseDescriptor>();
        var descriptor = registry.Resolve("exercises");

        var (lesson, deletedLesson) = await SeedLessonsAsync(db);
        var now = DateTime.UtcNow;

        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = lesson.Id,
            title = "Sum Two Numbers",
            description = "Read a and b and print a + b.",
            starterCode = "a = int(input())",
            solutionCode = "print(int(input()) + int(input()))",
            difficulty = "Easy",
            testCases = new[]
            {
                new { input = "2\n3", expectedOutput = "5", isHidden = false, orderIndex = 1 },
                new { input = "10\n20", expectedOutput = "30", isHidden = true, orderIndex = 2 }
            }
        }), now);
        await db.SaveChangesAsync();

        var created = await db.Exercises
            .AsNoTracking()
            .Include(e => e.TestCases)
            .SingleAsync(e => e.Id == id);

        created.Title.Should().Be("Sum Two Numbers");
        created.OrderIndex.Should().Be(1);
        created.TestCases.Should().HaveCount(2);
        created.TestCases.Count(tc => tc.IsHidden).Should().Be(1);

        // Deleted lesson rejected with NotFoundException
        Func<Task> badLesson = () => descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = deletedLesson.Id,
            title = "X",
            description = "Y"
        }), now);
        await badLesson.Should().ThrowAsync<NotFoundException>();

        // Update atomically replaces testCases and preserves unspecified fields
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            title = "Sum Updated",
            testCases = new[]
            {
                new { input = "0\n0", expectedOutput = "0", isHidden = false }
            }
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Exercises
            .AsNoTracking()
            .Include(e => e.TestCases)
            .SingleAsync(e => e.Id == id);

        updated.Title.Should().Be("Sum Updated");
        updated.Description.Should().Be("Read a and b and print a + b.");
        updated.TestCases.Should().ContainSingle();
        updated.TestCases.Single().ExpectedOutput.Should().Be("0");
    }

    [Fact]
    public void InvalidNestedTestCases_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("exercise");
        var lessonId = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { lessonId, title = "Ex" }), // missing description
            JsonSerializer.Serialize(new { lessonId, title = "Ex", description = "Desc", solutionCode = (string?)null }), // explicit null on required SolutionCode
            JsonSerializer.Serialize(new { lessonId, title = "Ex", description = "Desc", testCases = Array.Empty<object>() }), // empty testCases array
            JsonSerializer.Serialize(new { lessonId, title = "Ex", description = "Desc", testCases = new[] { new { input = "1" } } }), // missing expectedOutput
            JsonSerializer.Serialize(new { lessonId, title = "Ex", description = "Desc", testCases = new[] { new { input = "1", expectedOutput = "1", extra = true } } }),
            JsonSerializer.Serialize(new { lessonId, title = "Ex", description = "Desc", testCases = new[] { new { input = "1", expectedOutput = "1", orderIndex = -1 } } })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>($"snapshot '{bad}' should be rejected")
                .Which.StatusCode.Should().Be(400);
        }
    }

    private static async Task<(Lesson Active, Lesson Deleted)> SeedLessonsAsync(CodeBacDbContext db)
    {
        var sub = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"Ex Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = sub.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var active = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "L", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var deleted = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "ح", TitleEn = "Del", OrderIndex = 2, IsDeleted = true, DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(sub);
        db.Units.Add(unit);
        db.Lessons.AddRange(active, deleted);
        await db.SaveChangesAsync();
        return (active, deleted);
    }
}

