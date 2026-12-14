using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Domain.Common;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SoftDeleteTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SoftDeleteTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void SoftDeletableEntities_HaveDeletedAtAndDeletedByColumns()
    {
        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql("Host=localhost;Database=codebac_model_check;Username=postgres;Password=postgres")
            .Options;

        using var db = new CodeBacDbContext(options);

        Type[] softDeletableTypes =
        [
            typeof(Subject),
            typeof(Unit),
            typeof(Lesson),
            typeof(LearningResource),
            typeof(GlossaryTerm),
            typeof(Summary),
            typeof(Exercise),
            typeof(Question),
            typeof(Quiz),
            typeof(MockExam)
        ];

        foreach (var type in softDeletableTypes)
        {
            typeof(ISoftDeletable).IsAssignableFrom(type).Should().BeTrue($"{type.Name} must implement ISoftDeletable");
            var entityType = db.Model.FindEntityType(type)!;
            entityType.FindProperty(nameof(ISoftDeletable.IsDeleted))!.GetColumnName().Should().Be("is_deleted");
            entityType.FindProperty(nameof(ISoftDeletable.DeletedAt))!.GetColumnName().Should().Be("deleted_at");
            entityType.FindProperty(nameof(ISoftDeletable.DeletedBy))!.GetColumnName().Should().Be("deleted_by");
        }

        // Non-soft-deletable entities must not receive soft-delete columns via BaseEntity.
        db.Model.FindEntityType(typeof(AuditLog))!.FindProperty("DeletedAt").Should().BeNull();
        db.Model.FindEntityType(typeof(User))!.FindProperty("DeletedAt").Should().BeNull();
    }

    [Fact]
    public async Task StudentQueriesExcludeDeletedRows()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var adminId = Guid.NewGuid();
        var studentId = Guid.NewGuid();
        var deletedAt = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

        db.Users.AddRange(
            new User
            {
                Id = adminId,
                Email = $"sd_admin_{adminId:N}@codebac.org",
                Role = UserRole.Admin,
                FullName = "SoftDelete Admin",
                CreatedAt = DateTime.UtcNow
            },
            new User
            {
                Id = studentId,
                Email = $"sd_student_{studentId:N}@codebac.org",
                Role = UserRole.Student,
                FullName = "SoftDelete Student",
                CreatedAt = DateTime.UtcNow
            });
        db.StudentProfiles.Add(new StudentProfile { StudentId = studentId, CreatedAt = DateTime.UtcNow });

        var activeSubject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة نشطة", TitleEn = $"Active Subject {studentId:N}" };
        var deletedSubject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة محذوفة", TitleEn = $"Deleted Subject {studentId:N}" };
        deletedSubject.MarkDeleted(adminId, deletedAt);

        var activeUnit = new Unit { Id = Guid.NewGuid(), SubjectId = activeSubject.Id, TitleAr = "وحدة نشطة", TitleEn = "Active Unit", OrderIndex = 1 };
        var deletedUnit = new Unit { Id = Guid.NewGuid(), SubjectId = activeSubject.Id, TitleAr = "وحدة محذوفة", TitleEn = "Deleted Unit", OrderIndex = 2 };
        deletedUnit.MarkDeleted(adminId, deletedAt);

        // Child lesson under a soft-deleted unit (not itself flagged IsDeleted) must still be hidden from student queries.
        var orphanedLesson = new Lesson { Id = Guid.NewGuid(), UnitId = deletedUnit.Id, TitleAr = "درس معلق", TitleEn = "Orphaned Lesson", OrderIndex = 1 };
        var deletedUnitQuiz = new Quiz { Id = Guid.NewGuid(), LessonId = orphanedLesson.Id, Title = "Orphaned Quiz" };
        var deletedUnitExercise = new Exercise { Id = Guid.NewGuid(), LessonId = orphanedLesson.Id, Title = "Orphaned Exercise", Description = "Solve", SolutionCode = "print(1)", OrderIndex = 1 };

        var activeLesson = new Lesson { Id = Guid.NewGuid(), UnitId = activeUnit.Id, TitleAr = "درس نشط", TitleEn = "Active Lesson", OrderIndex = 1 };
        var deletedLesson = new Lesson { Id = Guid.NewGuid(), UnitId = activeUnit.Id, TitleAr = "درس محذوف", TitleEn = "Deleted Lesson", OrderIndex = 2 };
        deletedLesson.MarkDeleted(adminId, deletedAt);

        var activeResource = new LearningResource { Id = Guid.NewGuid(), LessonId = activeLesson.Id, ResourceType = "video", Url = "https://example.com/active.mp4" };
        var deletedResource = new LearningResource { Id = Guid.NewGuid(), LessonId = activeLesson.Id, ResourceType = "article", Url = "https://example.com/deleted" };
        deletedResource.MarkDeleted(adminId, deletedAt);

        var deletedSummary = new Summary { Id = Guid.NewGuid(), LessonId = activeLesson.Id, Scope = SummaryScope.Lesson, Content = "Deleted summary" };
        deletedSummary.MarkDeleted(adminId, deletedAt);

        var termToken = $"sdterm{studentId:N}";
        var deletedTerm = new GlossaryTerm
        {
            Id = Guid.NewGuid(),
            TermAr = "مصطلح محذوف",
            TermEn = termToken,
            DefinitionAr = "تعريف",
            DefinitionEn = "Deleted definition",
            TermArNormalized = "مصطلح محذوف",
            DefinitionArNormalized = "تعريف"
        };
        deletedTerm.MarkDeleted(adminId, deletedAt);

        var activeExercise = new Exercise { Id = Guid.NewGuid(), LessonId = activeLesson.Id, Title = "Active Ex", Description = "Solve", SolutionCode = "print(1)", OrderIndex = 1 };
        var deletedExercise = new Exercise { Id = Guid.NewGuid(), LessonId = activeLesson.Id, Title = "Deleted Ex", Description = "Solve", SolutionCode = "print(2)", OrderIndex = 2 };
        deletedExercise.MarkDeleted(adminId, deletedAt);

        var deletedQuestion = new Question { Id = Guid.NewGuid(), LessonId = activeLesson.Id, QuestionText = "Deleted Q", QuestionType = "MultipleChoice", Difficulty = "Easy" };
        deletedQuestion.MarkDeleted(adminId, deletedAt);

        var activeQuiz = new Quiz { Id = Guid.NewGuid(), LessonId = activeLesson.Id, Title = "Active Quiz" };
        var deletedQuiz = new Quiz { Id = Guid.NewGuid(), LessonId = activeLesson.Id, Title = "Deleted Quiz" };
        deletedQuiz.MarkDeleted(adminId, deletedAt);

        var deletedExam = new MockExam { Id = Guid.NewGuid(), SubjectId = activeSubject.Id, Title = "Deleted Exam", DurationMinutes = 30 };
        deletedExam.MarkDeleted(adminId, deletedAt);
        var deletedSubjectExam = new MockExam { Id = Guid.NewGuid(), SubjectId = deletedSubject.Id, Title = "Deleted Subject Exam", DurationMinutes = 30 };

        db.Subjects.AddRange(activeSubject, deletedSubject);
        db.Units.AddRange(activeUnit, deletedUnit);
        db.Lessons.AddRange(activeLesson, deletedLesson, orphanedLesson);
        db.LearningResources.AddRange(activeResource, deletedResource);
        db.Summaries.Add(deletedSummary);
        db.GlossaryTerms.Add(deletedTerm);
        db.LessonGlossaryTerms.Add(new LessonGlossaryTerm { LessonId = activeLesson.Id, TermId = deletedTerm.Id });
        db.Exercises.AddRange(activeExercise, deletedExercise, deletedUnitExercise);
        db.Questions.Add(deletedQuestion);
        db.Quizzes.AddRange(activeQuiz, deletedQuiz, deletedUnitQuiz);
        db.QuizQuestions.Add(new QuizQuestion { QuizId = activeQuiz.Id, QuestionId = deletedQuestion.Id, OrderIndex = 1 });
        var deletedAttempt = new QuizAttempt { Id = Guid.NewGuid(), QuizId = deletedQuiz.Id, StudentId = studentId, AttemptNumber = 1, Status = QuizAttemptStatus.InProgress, StartedAt = DateTime.UtcNow, MaxScore = 10 };
        db.QuizAttempts.Add(deletedAttempt);
        db.MockExams.AddRange(deletedExam, deletedSubjectExam);
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);

        var subjects = await (await client.GetAsync("/api/v1/subjects")).Content.ReadFromJsonAsync<List<SubjectDto>>(TestJson.Options);
        subjects!.Select(s => s.Id).Should().NotContain(deletedSubject.Id);

        (await client.GetAsync($"/api/v1/subjects/{deletedSubject.Id}/units")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var units = await (await client.GetAsync($"/api/v1/subjects/{activeSubject.Id}/units")).Content.ReadFromJsonAsync<List<UnitDto>>(TestJson.Options);
        units!.Select(u => u.Id).Should().Contain(activeUnit.Id).And.NotContain(deletedUnit.Id);
        units!.Single(u => u.Id == activeUnit.Id).Lessons.Select(l => l.Id).Should().Contain(activeLesson.Id).And.NotContain(deletedLesson.Id);

        (await client.GetAsync($"/api/v1/lessons/{deletedLesson.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/lessons/{orphanedLesson.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var lessonDetail = await (await client.GetAsync($"/api/v1/lessons/{activeLesson.Id}")).Content.ReadFromJsonAsync<LessonDetailDto>(TestJson.Options);
        lessonDetail!.Resources.Select(r => r.Id).Should().Contain(activeResource.Id).And.NotContain(deletedResource.Id);
        lessonDetail.Summary.Should().BeNull();
        lessonDetail.GlossaryTerms.Select(t => t.Id).Should().NotContain(deletedTerm.Id);
        lessonDetail.ExerciseCount.Should().Be(1);

        (await client.GetAsync($"/api/v1/exercises/{deletedExercise.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/exercises/{deletedUnitExercise.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await client.GetAsync($"/api/v1/quizzes/{deletedQuiz.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/quizzes/{deletedUnitQuiz.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/quizzes/{deletedQuiz.Id}/attempts/{deletedAttempt.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var activeQuizDto = await (await client.GetAsync($"/api/v1/quizzes/{activeQuiz.Id}")).Content.ReadFromJsonAsync<QuizDto>(TestJson.Options);
        activeQuizDto!.QuestionCount.Should().Be(0);
        var startResp = await client.PostAsync($"/api/v1/quizzes/{activeQuiz.Id}/start", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await startResp.Content.ReadAsStringAsync()).Should().Contain("QUIZ_BANK_EMPTY");

        var examsResp = await client.GetAsync($"/api/v1/mock-exams?subjectId={activeSubject.Id}");
        examsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var examsBody = await examsResp.Content.ReadAsStringAsync();
        examsBody.Should().NotContain(deletedExam.Id.ToString());

        var orphanedExamsResp = await client.GetAsync("/api/v1/mock-exams");
        (await orphanedExamsResp.Content.ReadAsStringAsync()).Should().NotContain(deletedSubjectExam.Id.ToString());

        var glossaryResp = await client.GetAsync($"/api/v1/glossary?search={termToken}");
        var glossary = await glossaryResp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        glossary!.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task AdminCanSeeDeletedRows()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var adminId = Guid.NewGuid();
        var deletedAt = new DateTime(2026, 12, 14, 1, 2, 3, DateTimeKind.Utc);

        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = "Admin Restore Subject" };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "Admin Restore Unit", OrderIndex = 1 };
        var lesson = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "درس", TitleEn = "Admin Restore Lesson", OrderIndex = 1 };
        lesson.MarkDeleted(adminId, deletedAt);

        var exercise = new Exercise { Id = Guid.NewGuid(), LessonId = lesson.Id, Title = "Ex", Description = "Desc", SolutionCode = "print(1)", OrderIndex = 1 };
        exercise.MarkDeleted(adminId, deletedAt);

        var question = new Question { Id = Guid.NewGuid(), LessonId = lesson.Id, QuestionText = "Q", QuestionType = "MultipleChoice", Difficulty = "Easy" };
        question.MarkDeleted(adminId, deletedAt);

        var quiz = new Quiz { Id = Guid.NewGuid(), LessonId = lesson.Id, Title = "Quiz" };
        quiz.MarkDeleted(adminId, deletedAt);

        var mockExam = new MockExam { Id = Guid.NewGuid(), SubjectId = subject.Id, Title = "Exam", DurationMinutes = 30 };
        mockExam.MarkDeleted(adminId, deletedAt);

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Exercises.Add(exercise);
        db.Questions.Add(question);
        db.Quizzes.Add(quiz);
        db.MockExams.Add(mockExam);
        await db.SaveChangesAsync();

        // Standard (student-facing) filtered queries hide deleted rows.
        (await db.Lessons.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lesson.Id)).Should().BeNull();
        (await db.Exercises.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exercise.Id)).Should().BeNull();

        // Admin / restore queries with IgnoreQueryFilters() see deleted rows and metadata.
        var deletedLesson = await db.Lessons.IgnoreQueryFilters().SingleAsync(l => l.Id == lesson.Id);
        deletedLesson.IsDeleted.Should().BeTrue();
        deletedLesson.DeletedAt.Should().Be(deletedAt);
        deletedLesson.DeletedBy.Should().Be(adminId);

        (await db.Exercises.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == exercise.Id)).DeletedBy.Should().Be(adminId);
        (await db.Questions.IgnoreQueryFilters().AsNoTracking().SingleAsync(q => q.Id == question.Id)).DeletedAt.Should().Be(deletedAt);
        (await db.Quizzes.IgnoreQueryFilters().AsNoTracking().SingleAsync(q => q.Id == quiz.Id)).DeletedBy.Should().Be(adminId);
        (await db.MockExams.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == mockExam.Id)).DeletedAt.Should().Be(deletedAt);

        // Restoring via domain helper clears soft-delete fields and restores visibility.
        deletedLesson.Restore();
        await db.SaveChangesAsync();

        var restoredLesson = await db.Lessons.AsNoTracking().SingleOrDefaultAsync(l => l.Id == lesson.Id);
        restoredLesson.Should().NotBeNull();
        restoredLesson!.IsDeleted.Should().BeFalse();
        restoredLesson.DeletedAt.Should().BeNull();
        restoredLesson.DeletedBy.Should().BeNull();
    }
}
