using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Exercises;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SchemaTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SchemaTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void SpecColumnsExist()
    {
        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql("Host=localhost;Database=codebac_model_check;Username=postgres;Password=postgres")
            .Options;

        using var db = new CodeBacDbContext(options);

        var lesson = db.Model.FindEntityType(typeof(Lesson))!;
        lesson.FindProperty(nameof(Lesson.TextbookReference))!.GetColumnName().Should().Be("textbook_reference");
        lesson.FindProperty(nameof(Lesson.EstimatedDuration))!.GetColumnName().Should().Be("estimated_duration");
        lesson.GetIndexes().Should().Contain(idx =>
            idx.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "unit_id", "order_index" }));

        var exercise = db.Model.FindEntityType(typeof(Exercise))!;
        exercise.FindProperty(nameof(Exercise.Difficulty))!.GetColumnName().Should().Be("difficulty");
        exercise.GetIndexes().Should().Contain(idx =>
            idx.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "lesson_id" }));

        var question = db.Model.FindEntityType(typeof(Question))!;
        question.FindProperty(nameof(Question.TextbookReference))!.GetColumnName().Should().Be("textbook_reference");
        question.GetIndexes().Should().Contain(idx =>
            idx.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "lesson_id" }));
    }

    [Fact]
    public void RenamedColumnsExist()
    {
        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql("Host=localhost;Database=codebac_model_check;Username=postgres;Password=postgres")
            .Options;

        using var db = new CodeBacDbContext(options);

        var resource = db.Model.FindEntityType(typeof(LearningResource))!;
        resource.FindProperty(nameof(LearningResource.Title))!.GetColumnName().Should().Be("title");
        resource.FindProperty("Caption").Should().BeNull();

        var revision = db.Model.FindEntityType(typeof(ContentRevision))!;
        revision.FindProperty(nameof(ContentRevision.EntityType))!.GetColumnName().Should().Be("content_type");
        revision.FindProperty(nameof(ContentRevision.ContentSnapshot))!.GetColumnName().Should().Be("content_data");
        revision.FindProperty(nameof(ContentRevision.AuthorId))!.GetColumnName().Should().Be("created_by");
        revision.FindProperty(nameof(ContentRevision.RevisionNumber))!.GetColumnName().Should().Be("revision_number");
        var contentIdProp = revision.FindProperty(nameof(ContentRevision.EntityId))!;
        contentIdProp.GetColumnName().Should().Be("content_id");
        contentIdProp.IsNullable.Should().BeTrue();
    }

    [Fact]
    public async Task SpecColumns_RoundTrip_TextbookReference_EstimatedDuration_And_Difficulty()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"schema_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = "Schema Test Student",
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile { StudentId = studentId, CreatedAt = DateTime.UtcNow });

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة اختبار",
            TitleEn = "Schema Subject",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة",
            TitleEn = "Unit",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس بمرجع",
            TitleEn = "Referenced Lesson",
            TextbookReference = "Unit 2, pp. 42-48",
            EstimatedDuration = 25,
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Hard Exercise",
            Description = "Solve",
            SolutionCode = "print(1)",
            Difficulty = "Hard",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var question = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = "Question text",
            QuestionType = "MultipleChoice",
            Difficulty = "Medium",
            TextbookReference = "Unit 2, Q4",
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.Questions.Add(question);
        await db.SaveChangesAsync();

        var reloadedQuestion = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == question.Id);
        reloadedQuestion.TextbookReference.Should().Be("Unit 2, Q4");

        var client = _factory.CreateAuthenticatedClient(studentId);

        var unitsResp = await client.GetAsync($"/api/v1/subjects/{subject.Id}/units");
        unitsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var units = await unitsResp.Content.ReadFromJsonAsync<List<UnitDto>>(TestJson.Options);
        var summary = units!.Single().Lessons.Single();
        summary.TextbookReference.Should().Be("Unit 2, pp. 42-48");
        summary.EstimatedDuration.Should().Be(25);

        var lessonResp = await client.GetAsync($"/api/v1/lessons/{lesson.Id}");
        lessonResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await lessonResp.Content.ReadFromJsonAsync<LessonDetailDto>(TestJson.Options);
        detail!.TextbookReference.Should().Be("Unit 2, pp. 42-48");
        detail.EstimatedDuration.Should().Be(25);

        var exResp = await client.GetAsync($"/api/v1/exercises/{exercise.Id}");
        exResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var exDetail = await exResp.Content.ReadFromJsonAsync<ExerciseDetailDto>(TestJson.Options);
        exDetail!.Difficulty.Should().Be("Hard");

        // Omitted optional metadata round-trips as null rather than invented defaults
        var bareLesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس بدون مرجع",
            TitleEn = "Bare Lesson",
            OrderIndex = 2,
            CreatedAt = DateTime.UtcNow
        };
        var bareExercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = bareLesson.Id,
            Title = "Bare Exercise",
            Description = "Solve",
            SolutionCode = "print(2)",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };
        var bareQuestion = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = bareLesson.Id,
            QuestionText = "Bare question",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = DateTime.UtcNow
        };
        db.Lessons.Add(bareLesson);
        db.Exercises.Add(bareExercise);
        db.Questions.Add(bareQuestion);
        await db.SaveChangesAsync();

        var reloadedBareQuestion = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == bareQuestion.Id);
        reloadedBareQuestion.TextbookReference.Should().BeNull();

        var bareLessonResp = await client.GetAsync($"/api/v1/lessons/{bareLesson.Id}");
        bareLessonResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var bareLessonDetail = await bareLessonResp.Content.ReadFromJsonAsync<LessonDetailDto>(TestJson.Options);
        bareLessonDetail!.TextbookReference.Should().BeNull();
        bareLessonDetail.EstimatedDuration.Should().BeNull();

        var bareExResp = await client.GetAsync($"/api/v1/exercises/{bareExercise.Id}");
        bareExResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var bareExDetail = await bareExResp.Content.ReadFromJsonAsync<ExerciseDetailDto>(TestJson.Options);
        bareExDetail!.Difficulty.Should().BeNull();
    }
}
