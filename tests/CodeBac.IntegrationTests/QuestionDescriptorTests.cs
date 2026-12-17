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

