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

