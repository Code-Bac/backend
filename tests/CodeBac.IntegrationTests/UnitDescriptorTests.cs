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

public class UnitDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public UnitDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_Updates()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("unit").Should().BeOfType<UnitDescriptor>();
        var descriptor = registry.Resolve("units");

        var subject1 = new Subject { Id = Guid.NewGuid(), TitleAr = "م1", TitleEn = $"U Sub1 {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var subject2 = new Subject { Id = Guid.NewGuid(), TitleAr = "م2", TitleEn = $"U Sub2 {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var deletedSubject = new Subject { Id = Guid.NewGuid(), TitleAr = "محذوفة", TitleEn = "Del", IsDeleted = true, DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
        db.Subjects.AddRange(subject1, subject2, deletedSubject);
        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var unit1Id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            subjectId = subject1.Id,
            titleAr = "الوحدة الأولى",
            titleEn = "Unit One",
            description = "Basics"
        }), now);
        await db.SaveChangesAsync();

        var unit2Id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            subjectId = subject1.Id,
            titleAr = "الوحدة الثانية",
            titleEn = "Unit Two"
        }), now);
        await db.SaveChangesAsync();

        var created1 = await db.Units.AsNoTracking().SingleAsync(u => u.Id == unit1Id);
        var created2 = await db.Units.AsNoTracking().SingleAsync(u => u.Id == unit2Id);
        created1.OrderIndex.Should().Be(1);
        created2.OrderIndex.Should().Be(2);

        // Deleted subject rejected with NotFoundException
        Func<Task> badSubject = () => descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            subjectId = deletedSubject.Id,
            titleAr = "و",
            titleEn = "U"
        }), now);
        await badSubject.Should().ThrowAsync<NotFoundException>();

        // Update moves subject and clears nullable description
        await descriptor.UpdateFromSnapshotAsync(db, unit1Id, JsonSerializer.Serialize(new
        {
            subjectId = subject2.Id,
            titleEn = "Unit One Revised",
            description = (string?)null,
            orderIndex = 4
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Units.AsNoTracking().SingleAsync(u => u.Id == unit1Id);
        updated.SubjectId.Should().Be(subject2.Id);
        updated.TitleAr.Should().Be("الوحدة الأولى");
        updated.TitleEn.Should().Be("Unit One Revised");
        updated.Description.Should().BeNull();
        updated.OrderIndex.Should().Be(4);
    }

    [Fact]
    public void MissingOrInvalidField_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("unit");

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { titleAr = "و", titleEn = "U" }), // missing subjectId
            JsonSerializer.Serialize(new { subjectId = Guid.NewGuid(), titleAr = "و" }), // missing titleEn
            JsonSerializer.Serialize(new { subjectId = Guid.NewGuid(), titleAr = "و", titleEn = "U", orderIndex = -2 }),
            JsonSerializer.Serialize(new { subjectId = Guid.NewGuid(), titleAr = "و", titleEn = "U", extra = true })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
        }

        Action nullOrderUpdate = () => descriptor.ValidateSnapshot(
            JsonSerializer.Serialize(new { orderIndex = (int?)null }), isCreate: false);
        nullOrderUpdate.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
    }
}

