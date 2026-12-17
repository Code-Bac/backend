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

public class GlossaryDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public GlossaryDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_Normalizes_And_UpdatesLinks()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("glossary").Should().BeOfType<GlossaryDescriptor>();
        registry.Resolve("glossary-terms").Should().BeOfType<GlossaryDescriptor>();
        var descriptor = registry.Resolve("glossary");

        var (l1, l2, deletedLesson) = await SeedLessonsAsync(db);
        var now = DateTime.UtcNow;

        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            termAr = "خَوَارِزْمِيَّة",
            termEn = $"Algorithm {Guid.NewGuid():N}",
            definitionAr = "مَجْمُوعَةُ خُطُوَاتٍ",
            definitionEn = "Ordered steps",
            lessonIds = new[] { l1.Id }
        }), now);
        await db.SaveChangesAsync();

        var created = await db.GlossaryTerms
            .AsNoTracking()
            .Include(g => g.LessonTerms)
            .SingleAsync(g => g.Id == id);

        created.TermArNormalized.Should().Be(ArabicTextNormalizer.Normalize("خَوَارِزْمِيَّة"));
        created.DefinitionArNormalized.Should().Be(ArabicTextNormalizer.Normalize("مَجْمُوعَةُ خُطُوَاتٍ"));
        created.LessonTerms.Select(lt => lt.LessonId).Should().Equal(l1.Id);

        // Missing / soft-deleted lesson link throws NotFoundException
        Func<Task> badLink = () => descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            termAr = "مصطلح",
            termEn = "Term",
            definitionAr = "تعريف",
            definitionEn = "Def",
            lessonIds = new[] { deletedLesson.Id }
        }), now);
        await badLink.Should().ThrowAsync<NotFoundException>();

        // Update with overlapping + new lesson link (l1 kept, l2 added) works without PK conflict and refreshes normalized Arabic
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            termAr = "دَالَّة",
            lessonIds = new[] { l1.Id, l2.Id }
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.GlossaryTerms
            .AsNoTracking()
            .Include(g => g.LessonTerms)
            .SingleAsync(g => g.Id == id);

        updated.TermAr.Should().Be("دَالَّة");
        updated.TermArNormalized.Should().Be(ArabicTextNormalizer.Normalize("دَالَّة"));
        updated.LessonTerms.Select(lt => lt.LessonId).Should().BeEquivalentTo(new[] { l1.Id, l2.Id });
    }

    [Fact]
    public void MissingOrDuplicateField_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("glossary");
        var dupGuid = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { termAr = "ت", termEn = "T", definitionAr = "د" }), // missing definitionEn
            JsonSerializer.Serialize(new { termAr = "ت", termEn = "T", definitionAr = "د", definitionEn = "D", lessonIds = new[] { dupGuid, dupGuid } }), // duplicate link ID
            JsonSerializer.Serialize(new { termAr = "ت", termEn = "T", definitionAr = "د", definitionEn = "D", lessonIds = new[] { Guid.Empty } }),
            JsonSerializer.Serialize(new { termAr = "ت", termEn = "T", definitionAr = "د", definitionEn = "D", unknown = "x" })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
        }
    }

    private static async Task<(Lesson L1, Lesson L2, Lesson Deleted)> SeedLessonsAsync(CodeBacDbContext db)
    {
        var sub = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"G Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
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

