using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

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

public class MockExamDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public MockExamDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_Updates_And_AllTenTypesRegistered()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.RegisteredCanonicalTypes.Should().BeEquivalentTo(new[]
        {
            "subject",
            "unit",
            "lesson",
            "glossary",
            "resource",
            "summary",
            "question",
            "exercise",
            "quiz",
            "mock-exam"
        });

        registry.Resolve("mock-exam").Should().BeOfType<MockExamDescriptor>();
        var descriptor = registry.Resolve("mock-exams");

        var (subject, q1, q2, q3, deletedSubject) = await SeedExamFixturesAsync(db);
        var now = DateTime.UtcNow;

        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            subjectId = subject.Id,
            title = "Final Python Mock Exam",
            durationMinutes = 45,
            maxAttempts = 3,
            scorePolicy = "Highest",
            questionIds = new[] { q1.Id, q2.Id }
        }), now);
        await db.SaveChangesAsync();

        var created = await db.MockExams
            .AsNoTracking()
            .Include(m => m.Questions)
            .SingleAsync(m => m.Id == id);

        created.SubjectId.Should().Be(subject.Id);
        created.DurationMinutes.Should().Be(45);
        created.ScorePolicy.Should().Be("Highest");
        created.Questions.OrderBy(mq => mq.OrderIndex).Select(mq => mq.QuestionId)
            .Should().Equal(q1.Id, q2.Id);

        // Deleted subject throws NotFoundException
        Func<Task> badSub = () => descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            subjectId = deletedSubject.Id,
            title = "Bad Exam",
            durationMinutes = 30,
            questionIds = new[] { q1.Id }
        }), now);
        await badSub.Should().ThrowAsync<NotFoundException>();

        // Diff-based update retains q2 (OrderIndex 1) + adds q3 (OrderIndex 2), removes q1
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            durationMinutes = 60,
            scorePolicy = "Latest",
            questionIds = new[] { q2.Id, q3.Id }
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.MockExams
            .AsNoTracking()
            .Include(m => m.Questions)
            .SingleAsync(m => m.Id == id);

        updated.DurationMinutes.Should().Be(60);
        updated.ScorePolicy.Should().Be("Latest");
        updated.Questions.OrderBy(mq => mq.OrderIndex).Select(mq => mq.QuestionId)
            .Should().Equal(q2.Id, q3.Id);
    }

    [Fact]
    public void InvalidDurationOrNestedQuestions_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("mock-exam");
        var subjectId = Guid.NewGuid();
        var qId = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { subjectId, title = "Exam", questionIds = new[] { qId } }), // missing durationMinutes
            JsonSerializer.Serialize(new { subjectId, title = "Exam", durationMinutes = 0, questionIds = new[] { qId } }),
            JsonSerializer.Serialize(new { subjectId, title = "Exam", durationMinutes = 30, questionIds = Array.Empty<Guid>() }),
            JsonSerializer.Serialize(new { subjectId, title = "Exam", durationMinutes = 30, questionIds = new[] { qId, qId } }),
            JsonSerializer.Serialize(new { subjectId, title = "Exam", durationMinutes = 30, questionIds = new[] { qId }, scorePolicy = "Invalid" })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>($"snapshot '{bad}' should be rejected")
                .Which.StatusCode.Should().Be(400);
        }
    }

    private static async Task<(Subject Subject, Question Q1, Question Q2, Question Q3, Subject DeletedSub)> SeedExamFixturesAsync(CodeBacDbContext db)
    {
        var sub = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"ME Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var deletedSub = new Subject { Id = Guid.NewGuid(), TitleAr = "ح", TitleEn = $"ME Del {Guid.NewGuid():N}", IsDeleted = true, DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = sub.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "L", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var q1 = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q1", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };
        var q2 = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q2", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };
        var q3 = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q3", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };

        db.Subjects.AddRange(sub, deletedSub);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Questions.AddRange(q1, q2, q3);
        await db.SaveChangesAsync();
        return (sub, q1, q2, q3, deletedSub);
    }
}

public class QuestionDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public QuestionDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_AtomicallyReplacesOptions()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("question").Should().BeOfType<QuestionDescriptor>();
        var descriptor = registry.Resolve("questions");

        var lesson = await SeedLessonAsync(db);
        var now = DateTime.UtcNow;

        // 1. Create using string[] options + correctIndex
        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = lesson.Id,
            questionText = "What is 2 + 2?",
            questionType = "MultipleChoice",
            difficulty = "Easy",
            explanation = "Basic arithmetic.",
            options = new[] { "3", "4", "5" },
            correctIndex = 1
        }), now);
        await db.SaveChangesAsync();

        var created = await db.Questions
            .AsNoTracking()
            .Include(q => q.Options)
            .SingleAsync(q => q.Id == id);

        created.QuestionText.Should().Be("What is 2 + 2?");
        created.Options.Should().HaveCount(3);
        created.Options.Single(o => o.IsCorrect).OptionText.Should().Be("4");

        // 2. Update using object[] options atomically replaces all AnswerOptions
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            questionText = "What is 3 + 3?",
            options = new[]
            {
                new { optionText = "5", isCorrect = false },
                new { optionText = "6", isCorrect = true }
            }
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Questions
            .AsNoTracking()
            .Include(q => q.Options)
            .SingleAsync(q => q.Id == id);

        updated.QuestionText.Should().Be("What is 3 + 3?");
        updated.Options.Should().HaveCount(2);
        updated.Options.Select(o => o.OptionText).Should().BeEquivalentTo(new[] { "5", "6" });
        updated.Options.Single(o => o.IsCorrect).OptionText.Should().Be("6");
    }

    [Fact]
    public void MissingOrInvalidOptions_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("question");
        var lessonId = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { lessonId, questionText = "Q?" }), // missing options
            JsonSerializer.Serialize(new { lessonId, questionText = "Q?", options = new[] { "OnlyOne" }, correctIndex = 0 }), // < 2 options
            JsonSerializer.Serialize(new { lessonId, questionText = "Q?", options = new[] { "A", "B" } }), // missing correctIndex
            JsonSerializer.Serialize(new { lessonId, questionText = "Q?", options = new[] { "A", "B" }, correctIndex = 5 }), // out-of-range index
            JsonSerializer.Serialize(new
            {
                lessonId,
                questionText = "Q?",
                options = new[]
                {
                    new { optionText = "A", isCorrect = false },
                    new { optionText = "B", isCorrect = false }
                }
            }), // 0 correct
            JsonSerializer.Serialize(new
            {
                lessonId,
                questionText = "Q?",
                options = new[]
                {
                    new { optionText = "A", isCorrect = true },
                    new { optionText = "B", isCorrect = true }
                }
            }), // 2 correct
            JsonSerializer.Serialize(new
            {
                lessonId,
                questionText = "Q?",
                options = new[]
                {
                    new { optionText = "A", isCorrect = true },
                    new { optionText = "B", isCorrect = false }
                },
                correctIndex = 0
            }) // correctIndex forbidden with object options
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>($"snapshot '{bad}' should be rejected")
                .Which.StatusCode.Should().Be(400);
        }

        // Update cannot pass correctIndex without options
        Action orphanIndex = () => descriptor.ValidateSnapshot(
            JsonSerializer.Serialize(new { correctIndex = 0 }), isCreate: false);
        orphanIndex.Should().Throw<ValidationAppException>().Which.StatusCode.Should().Be(400);
    }

    private static async Task<Lesson> SeedLessonAsync(CodeBacDbContext db)
    {
        var sub = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"Q Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = sub.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "L", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(sub);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }
}

public class QuizDescriptorTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public QuizDescriptorTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ValidSnapshot_Creates_And_UpdatesQuestionCollection()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.Resolve("quiz").Should().BeOfType<QuizDescriptor>();
        var descriptor = registry.Resolve("quizzes");

        var (lesson, q1, q2, q3, deletedQuestion) = await SeedQuizFixturesAsync(db);
        var now = DateTime.UtcNow;

        var id = await descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = lesson.Id,
            title = "Lesson 1 Quiz",
            maxAttempts = 2,
            scorePolicy = "latest",
            questionIds = new[] { q1.Id, q2.Id }
        }), now);
        await db.SaveChangesAsync();

        var created = await db.Quizzes
            .AsNoTracking()
            .Include(q => q.QuizQuestions)
            .SingleAsync(q => q.Id == id);

        created.Title.Should().Be("Lesson 1 Quiz");
        created.MaxAttempts.Should().Be(2);
        created.ScorePolicy.Should().Be("Latest");
        created.QuizQuestions.OrderBy(qq => qq.OrderIndex).Select(qq => qq.QuestionId)
            .Should().Equal(q1.Id, q2.Id);

        // Soft-deleted question throws NotFoundException
        Func<Task> badQ = () => descriptor.CreateFromSnapshotAsync(db, JsonSerializer.Serialize(new
        {
            lessonId = lesson.Id,
            title = "Bad Q Quiz",
            questionIds = new[] { deletedQuestion.Id }
        }), now);
        await badQ.Should().ThrowAsync<NotFoundException>();

        // Diff-based update retains q2 (with updated OrderIndex=1), removes q1, adds q3 (OrderIndex=2)
        await descriptor.UpdateFromSnapshotAsync(db, id, JsonSerializer.Serialize(new
        {
            title = "Lesson 1 Quiz v2",
            scorePolicy = "highest",
            questionIds = new[] { q2.Id, q3.Id }
        }), now.AddMinutes(1));
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var updated = await db.Quizzes
            .AsNoTracking()
            .Include(q => q.QuizQuestions)
            .SingleAsync(q => q.Id == id);

        updated.Title.Should().Be("Lesson 1 Quiz v2");
        updated.ScorePolicy.Should().Be("Highest");
        updated.QuizQuestions.OrderBy(qq => qq.OrderIndex).Select(qq => qq.QuestionId)
            .Should().Equal(q2.Id, q3.Id);
    }

    [Fact]
    public void InvalidNestedQuestionsOrPolicy_IsRejected()
    {
        using var scope = _factory.Services.CreateScope();
        var descriptor = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Resolve("quiz");
        var lessonId = Guid.NewGuid();
        var qId = Guid.NewGuid();

        foreach (var bad in new[]
        {
            "{}",
            JsonSerializer.Serialize(new { lessonId, title = "Q" }), // missing questionIds
            JsonSerializer.Serialize(new { lessonId, title = "Q", questionIds = Array.Empty<Guid>() }), // empty questionIds
            JsonSerializer.Serialize(new { lessonId, title = "Q", questionIds = new[] { qId, qId } }), // duplicate
            JsonSerializer.Serialize(new { lessonId, title = "Q", questionIds = new[] { qId }, maxAttempts = 0 }),
            JsonSerializer.Serialize(new { lessonId, title = "Q", questionIds = new[] { qId }, scorePolicy = "Average" })
        })
        {
            Action act = () => descriptor.ValidateSnapshot(bad, isCreate: true);
            act.Should().Throw<ValidationAppException>($"snapshot '{bad}' should be rejected")
                .Which.StatusCode.Should().Be(400);
        }
    }

    private static async Task<(Lesson Lesson, Question Q1, Question Q2, Question Q3, Question DeletedQ)> SeedQuizFixturesAsync(CodeBacDbContext db)
    {
        var sub = new Subject { Id = Guid.NewGuid(), TitleAr = "م", TitleEn = $"Quiz Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = sub.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "L", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var q1 = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q1", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };
        var q2 = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q2", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };
        var q3 = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q3", QuestionType = "MultipleChoice", Difficulty = "Easy", CreatedAt = DateTime.UtcNow };
        var del = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Del", QuestionType = "MultipleChoice", Difficulty = "Easy", IsDeleted = true, DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow };

        db.Subjects.Add(sub);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Questions.AddRange(q1, q2, q3, del);
        await db.SaveChangesAsync();
        return (lesson, q1, q2, q3, del);
    }
}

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
