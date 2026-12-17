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

