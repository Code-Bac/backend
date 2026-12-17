using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SubjectDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SubjectDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_Updates()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("subject").Should().BeOfType<SubjectDescriptor>();
        var descriptor = registry.Resolve("subjects");

        var now = DateTime.UtcNow;
        var createSnap = JsonSerializer.Serialize(new
        {
            titleAr = "البرمجة ببايثون",
            titleEn = $"Python Programming {Guid.NewGuid():N}",
            description = "Foundational Python curriculum"
        });

        var id = await descriptor.CreateFromSnapshotAsync(db, createSnap, now);
        await db.SaveChangesAsync();

        var created = await db.Subjects.AsNoTracking().SingleAsync(s => s.Id == id);
        created.TitleAr.Should().Be("البرمجة ببايثون");
        created.Description.Should().Be("Foundational Python curriculum");

        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            titleEn = "Python Core",
            description = (string?)null
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Subjects.AsNoTracking().SingleAsync(s => s.Id == id);
        updated.TitleAr.Should().Be("البرمجة ببايثون");
        updated.TitleEn.Should().Be("Python Core");
        updated.Description.Should().BeNull();

        // Missing or soft-deleted subject throws NotFoundException
        Func<Task> missing = () => descriptor.UpdateFromSnapshotAsync(
            db, Guid.NewGuid(), JsonSerializer.Serialize(new { titleEn = "X" }), now);
        await missing.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public void InvalidSnapshot_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("subject");

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { titleAr = "مادة" }), // missing titleEn
            JsonSerializer.Serialize(new { titleAr = " ", titleEn = "Subject" }),
            JsonSerializer.Serialize(new { titleAr = "مادة", titleEn = "Subject", extra = 1 })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
        }
    }
}

