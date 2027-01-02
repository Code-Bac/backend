using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

public class CurriculumIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CurriculumIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<CodeBacDbContext> GetDbContextAsync()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private async Task<User> CreateStudentUserAsync(CodeBacDbContext db, Guid studentId)
    {
        var user = new User
        {
            Id = studentId,
            Email = $"student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"Test Student {studentId:N}",
            CreatedAt = DateTime.UtcNow
        };
        db.Users.Add(user);

        var profile = new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            CreatedAt = DateTime.UtcNow
        };
        db.StudentProfiles.Add(profile);
        await db.SaveChangesAsync();

        return user;
    }

    [Fact]
    public async Task GetSubjects_ReturnsSuccess_WithProgressCalculation()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة الحاسب الآلي",
            TitleEn = "Computer Science",
            Description = "Introductory CS",
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);

        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "الوحدة الأولى",
            TitleEn = "Unit 1",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Units.Add(unit);

        var lesson1 = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "الدرس الأول",
            TitleEn = "Lesson 1",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };

        var lesson2 = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "الدرس الثاني",
            TitleEn = "Lesson 2",
            OrderIndex = 2,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Lessons.AddRange(lesson1, lesson2);

        // Mark lesson 1 completed
        var progress = new Progress
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            LessonId = lesson1.Id,
            Status = ProgressStatus.Completed,
            CompletionPercentage = 100m,
            LastAccessedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        db.Progresses.Add(progress);
        await db.SaveChangesAsync();

        // Act
        var response = await client.GetAsync("/api/v1/subjects");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var subjects = await response.Content.ReadFromJsonAsync<List<SubjectDto>>();
        subjects.Should().NotBeNull();
        var found = subjects!.FirstOrDefault(s => s.Id == subject.Id);
        found.Should().NotBeNull();
        found!.TotalLessons.Should().Be(2);
        found.CompletedLessons.Should().Be(1);
        found.ProgressPercentage.Should().Be(50.0m);
    }

    [Fact]
    public async Task GetSubjectUnits_ReturnsOrderedUnitsAndLessons_AndHandlesNotFound()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var subjectId = Guid.NewGuid();
        var subject = new Subject
        {
            Id = subjectId,
            TitleAr = "مادة البرمجة",
            TitleEn = "Programming",
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);

        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subjectId,
            TitleAr = "الوحدة الأساسية",
            TitleEn = "Core Unit",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Units.Add(unit);

        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "المتغيرات",
            TitleEn = "Variables",
            OrderIndex = 1,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        // Act: Valid Subject
        var validResponse = await client.GetAsync($"/api/v1/subjects/{subjectId}/units");
        validResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var units = await validResponse.Content.ReadFromJsonAsync<List<UnitDto>>(TestJson.Options);
        units.Should().NotBeNull();
        var foundUnit = units!.FirstOrDefault(u => u.Id == unit.Id);
        foundUnit.Should().NotBeNull();
        foundUnit!.Lessons.Should().HaveCount(1);
        foundUnit.Lessons[0].TitleEn.Should().Be("Variables");

        // Act: Non-existent Subject
        var missingResponse = await client.GetAsync($"/api/v1/subjects/{Guid.NewGuid()}/units");
        missingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetLesson_ReturnsDetail_AndUpsertsInProgress()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "س", TitleEn = "S", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس تفصيلي", TitleEn = "Detailed Lesson", Content = "# Markdown", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var summary = new Summary { Id = Guid.NewGuid(), LessonId = lesson.Id, Scope = SummaryScope.Lesson, Content = "Summary text", CreatedAt = DateTime.UtcNow };
        var resource = new LearningResource { Id = Guid.NewGuid(), LessonId = lesson.Id, ResourceType = "video", Url = "https://youtube.com/watch?v=123", CreatedAt = DateTime.UtcNow };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Summaries.Add(summary);
        db.LearningResources.Add(resource);
        await db.SaveChangesAsync();

        // Act
        var response = await client.GetAsync($"/api/v1/lessons/{lesson.Id}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await response.Content.ReadFromJsonAsync<LessonDetailDto>(TestJson.Options);
        detail.Should().NotBeNull();
        detail!.TitleEn.Should().Be("Detailed Lesson");
        detail.Content.Should().Be("# Markdown");
        detail.VideoUrl.Should().Be("https://youtube.com/watch?v=123");
        detail.Summary.Should().NotBeNull();
        detail.Summary!.Content.Should().Be("Summary text");
        detail.Status.Should().Be(ProgressStatus.InProgress);

        // Verify in database
        var progress = await db.Progresses.FirstOrDefaultAsync(p => p.StudentId == studentId && p.LessonId == lesson.Id);
        progress.Should().NotBeNull();
        progress!.Status.Should().Be(ProgressStatus.InProgress);
    }

    [Fact]
    public async Task PatchProgress_WhenLessonHasExercises_Returns409Conflict_ExercisesRequired()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "س", TitleEn = "S", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "L", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            Title = "Print Hello",
            Description = "Write code",
            StarterCode = "print()",
            OrderIndex = 1,
            CreatedAt = DateTime.UtcNow
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        await db.SaveChangesAsync();

        // Act
        var response = await client.PatchAsJsonAsync($"/api/v1/lessons/{lesson.Id}/progress", new ProgressUpdateDto(ProgressStatus.Completed), TestJson.Options);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("EXERCISES_REQUIRED");
    }

    [Fact]
    public async Task PatchProgress_WhenLessonHasZeroExercises_Awards10Points_AndIsIdempotent()
    {
        await using var db = await GetDbContextAsync();
        var studentId = Guid.NewGuid();
        await CreateStudentUserAsync(db, studentId);
        var client = _factory.CreateAuthenticatedClient(studentId);

        var profile = await db.StudentProfiles.FirstOrDefaultAsync(sp => sp.StudentId == studentId);
        profile.Should().NotBeNull();
        var initialPoints = profile!.TotalPoints;

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "س", TitleEn = "S", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "و", TitleEn = "U", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د", TitleEn = "Zero Exercises Lesson", OrderIndex = 1, CreatedAt = DateTime.UtcNow };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();

        // Act 1: First PATCH
        var response1 = await client.PatchAsJsonAsync($"/api/v1/lessons/{lesson.Id}/progress", new ProgressUpdateDto(ProgressStatus.Completed), TestJson.Options);
        response1.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify points updated
        await db.Entry(profile).ReloadAsync();
        profile.TotalPoints.Should().Be(initialPoints + 10);

        // Act 2: Idempotent duplicate PATCH
        var response2 = await client.PatchAsJsonAsync($"/api/v1/lessons/{lesson.Id}/progress", new ProgressUpdateDto(ProgressStatus.Completed), TestJson.Options);
        response2.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify points not awarded again
        await db.Entry(profile).ReloadAsync();
        profile.TotalPoints.Should().Be(initialPoints + 10);
    }
}
