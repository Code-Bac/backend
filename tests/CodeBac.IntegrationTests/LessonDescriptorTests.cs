using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class LessonDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public LessonDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
        var descriptor = registry.Resolve("lesson");

        var (unit, deletedUnit) = await SeedUnitsAsync(db);
        var now = DateTime.UtcNow;

        var snapshot1 = JsonSerializer.Serialize(new
        {
            unitId = unit.Id,
            titleAr = "مقدمة المتغيرات",
            titleEn = "Variables Intro",
            content = "Variables store values in memory.",
            textbookReference = "Ch. 1 p. 10",
            aiLessonKey = "تقنيات المعلومات للسلامة [1]: التشفير",
            estimatedDuration = 15
        });

        var id1 = await descriptor.CreateFromSnapshotAsync(db, snapshot1, now);
        await db.SaveChangesAsync();

        var created1 = await db.Lessons.AsNoTracking().SingleAsync(l => l.Id == id1);
        created1.UnitId.Should().Be(unit.Id);
        created1.TitleAr.Should().Be("مقدمة المتغيرات");
        created1.TitleEn.Should().Be("Variables Intro");
        created1.Content.Should().Be("Variables store values in memory.");
        created1.TextbookReference.Should().Be("Ch. 1 p. 10");
        created1.AiLessonKey.Should().Be("تقنيات المعلومات للسلامة [1]: التشفير");
        created1.EstimatedDuration.Should().Be(15);
        created1.OrderIndex.Should().Be(1);

        // Second lesson without explicit orderIndex increments OrderIndex
        var snapshot2 = JsonSerializer.Serialize(new
        {
            unitId = unit.Id,
            titleAr = "الأنواع البيانية",
            titleEn = "Data Types"
        });
        var id2 = await descriptor.CreateFromSnapshotAsync(db, snapshot2, now);
        await db.SaveChangesAsync();

        var created2 = await db.Lessons.AsNoTracking().SingleAsync(l => l.Id == id2);
        created2.OrderIndex.Should().Be(2);

        // Soft-deleted unit -> NotFoundException
        var badUnitSnapshot = JsonSerializer.Serialize(new
        {
            unitId = deletedUnit.Id,
            titleAr = "درس",
            titleEn = "Lesson"
        });
        Func<Task> badAct = () => descriptor.CreateFromSnapshotAsync(db, badUnitSnapshot, now);
        await badAct.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public void MissingField_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
        var descriptor = registry.Resolve("lesson");

        var validUnitId = Guid.NewGuid();
        var invalidSnapshots = new[]
        {
            "",
            "{not-json",
            "[]",
            "{}",
            JsonSerializer.Serialize(new { titleAr = "درس", titleEn = "Lesson" }), // missing unitId
            JsonSerializer.Serialize(new { unitId = Guid.Empty, titleAr = "درس", titleEn = "Lesson" }), // empty guid
            JsonSerializer.Serialize(new { unitId = validUnitId, titleAr = " ", titleEn = "Lesson" }), // blank titleAr
            JsonSerializer.Serialize(new { unitId = validUnitId, titleAr = "درس" }), // missing titleEn
            JsonSerializer.Serialize(new { unitId = validUnitId, titleAr = "درس", titleEn = "Lesson", orderIndex = -1 }), // negative orderIndex
            JsonSerializer.Serialize(new { unitId = validUnitId, titleAr = "درس", titleEn = "Lesson", estimatedDuration = 0 }), // non-positive duration
            JsonSerializer.Serialize(new { unitId = validUnitId, titleAr = "درس", titleEn = "Lesson", unknownProp = "extra" }) // extra unknown field
        };

        foreach (var snapshot in invalidSnapshots)
        {
            Action act = () => descriptor.ValidateSnapshot(snapshot, isCreate: true);
            var ex = act.Should().Throw<ValidationAppException>($"snapshot '{snapshot}' should be rejected").Which;
            ex.StatusCode.Should().Be(400);
            ex.ErrorCode.Should().Be(ErrorCodes.ValidationError);
        }

        // Update with empty object or unknown field is also rejected
        Action emptyUpdate = () => descriptor.ValidateSnapshot("{}", isCreate: false);
        emptyUpdate.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task UpdateFromSnapshot()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
        var descriptor = registry.Resolve("lesson");

        var (unit, _) = await SeedUnitsAsync(db);
        var now = DateTime.UtcNow;

        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            unitId = unit.Id,
            titleAr = "عنوان قديم",
            titleEn = "Old Title",
            content = "Initial content",
            textbookReference = "Ch. 1",
            aiLessonKey = "درس الكتاب الأول",
            estimatedDuration = 10,
            orderIndex = 3
        }), now);
        await db.SaveChangesAsync();

        var updateNow = now.AddMinutes(5);
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            titleEn = "Updated Title",
            textbookReference = (string?)null,
            aiLessonKey = "   ",
            estimatedDuration = 25
        }), updateNow);
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Lessons.AsNoTracking().SingleAsync(l => l.Id == id);
        updated.TitleAr.Should().Be("عنوان قديم"); // preserved
        updated.TitleEn.Should().Be("Updated Title");
        updated.Content.Should().Be("Initial content"); // preserved
        updated.TextbookReference.Should().BeNull(); // explicitly cleared
        updated.AiLessonKey.Should().BeNull(); // whitespace coerced to null
        updated.EstimatedDuration.Should().Be(25);
        updated.OrderIndex.Should().Be(3); // preserved

        // Missing or soft-deleted lesson throws NotFoundException
        Func<Task> missingAct = () => descriptor.UpdateFromSnapshotAsync(
            db, Guid.NewGuid(), JsonSerializer.Serialize(new { titleEn = "X" }), updateNow);
        await missingAct.Should().ThrowAsync<NotFoundException>();
    }

    private static async Task<(Unit ActiveUnit, Unit DeletedUnit)> SeedUnitsAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E1 Subject {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Unit 1", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var deletedUnit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "محذوفة", TitleEn = "Deleted", OrderIndex = 2, IsDeleted = true, DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.AddRange(unit, deletedUnit);
        await db.SaveChangesAsync();
        return (unit, deletedUnit);
    }
}

