using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.IntegrationTests;

internal static class ContentTypeTestMatrix
{
    public sealed record Prerequisites(
        Guid SubjectId,
        Guid UnitId,
        Guid LessonId,
        Guid QuestionId1,
        Guid QuestionId2);

    public static TheoryData<string> AllCanonicalTypes() =>
    [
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
    ];

    public static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role, string prefix = "matrix")
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"{prefix}_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"{prefix} {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    public static async Task<Prerequisites> SeedPrerequisitesAsync(CodeBacDbContext db)
    {
        var now = DateTime.UtcNow;
        var token = Guid.NewGuid().ToString("N");

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = $"مادة أساسية {token}",
            TitleEn = $"Base Subject {token}",
            CreatedAt = now
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = $"وحدة أساسية {token}",
            TitleEn = $"Base Unit {token}",
            OrderIndex = 1,
            CreatedAt = now
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = $"درس أساسي {token}",
            TitleEn = $"Base Lesson {token}",
            Content = "Python variables store values in memory and support arithmetic, strings, and boolean logic across programs.",
            OrderIndex = 1,
            CreatedAt = now
        };

        var q1 = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = $"Base Q1 {token}",
            QuestionType = "MultipleChoice",
            Difficulty = "Easy",
            CreatedAt = now
        };
        var q2 = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lesson.Id,
            QuestionText = $"Base Q2 {token}",
            QuestionType = "MultipleChoice",
            Difficulty = "Medium",
            CreatedAt = now.AddSeconds(1)
        };

        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        db.Questions.AddRange(q1, q2);
        db.AnswerOptions.AddRange(
            new AnswerOption { Id = Guid.NewGuid(), QuestionId = q1.Id, OptionText = "A", IsCorrect = true, CreatedAt = now },
            new AnswerOption { Id = Guid.NewGuid(), QuestionId = q1.Id, OptionText = "B", IsCorrect = false, CreatedAt = now },
            new AnswerOption { Id = Guid.NewGuid(), QuestionId = q2.Id, OptionText = "C", IsCorrect = true, CreatedAt = now },
            new AnswerOption { Id = Guid.NewGuid(), QuestionId = q2.Id, OptionText = "D", IsCorrect = false, CreatedAt = now });

        await db.SaveChangesAsync();
        return new Prerequisites(subject.Id, unit.Id, lesson.Id, q1.Id, q2.Id);
    }

    public static object BuildCreatePayload(string type, Prerequisites p, string token) => type switch
    {
        "subject" => new { titleAr = $"مادة {token}", titleEn = $"Subject {token}", description = $"Desc {token}" },
        "unit" => new { subjectId = p.SubjectId, titleAr = $"وحدة {token}", titleEn = $"Unit {token}", orderIndex = 1 },
        "lesson" => new { unitId = p.UnitId, titleAr = $"درس {token}", titleEn = $"Lesson {token}", content = $"Python lesson content explaining core programming concepts and examples for {token}.", orderIndex = 1 },
        "glossary" => new { termAr = $"مصطلح {token}", termEn = $"Term {token}", definitionAr = "تعريف", definitionEn = $"Def {token}", lessonIds = new[] { p.LessonId } },
        "resource" => new { lessonId = p.LessonId, resourceType = "Article", url = $"https://example.com/{token}", title = $"Resource {token}" },
        "summary" => new { lessonId = p.LessonId, scope = "Lesson", content = $"Summary {token}" },
        "question" => new
        {
            lessonId = p.LessonId,
            questionText = $"Question {token}?",
            questionType = "MultipleChoice",
            difficulty = "Easy",
            options = new[]
            {
                new { optionText = $"Opt A {token}", isCorrect = true },
                new { optionText = $"Opt B {token}", isCorrect = false }
            }
        },
        "exercise" => new
        {
            lessonId = p.LessonId,
            title = $"Exercise {token}",
            description = $"Solve {token}",
            starterCode = "print(1)",
            solutionCode = "print(2)",
            orderIndex = 1,
            testCases = new[]
            {
                new { input = "1", expectedOutput = "1", isHidden = false, orderIndex = 1 }
            }
        },
        "quiz" => new { lessonId = p.LessonId, title = $"Quiz {token}", maxAttempts = 3, scorePolicy = "Highest", questionIds = new[] { p.QuestionId1, p.QuestionId2 } },
        "mock-exam" => new { subjectId = p.SubjectId, title = $"Exam {token}", durationMinutes = 45, questionIds = new[] { p.QuestionId1, p.QuestionId2 } },
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static object BuildUpdatePayload(string type, string updatedToken) => type switch
    {
        "subject" => new { titleEn = $"Updated Subject {updatedToken}" },
        "unit" => new { titleEn = $"Updated Unit {updatedToken}" },
        "lesson" => new { titleEn = $"Updated Lesson {updatedToken}" },
        "glossary" => new { termEn = $"Updated Term {updatedToken}" },
        "resource" => new { title = $"Updated Resource {updatedToken}" },
        "summary" => new { content = $"Updated Summary {updatedToken}" },
        "question" => new { questionText = $"Updated Question {updatedToken}?" },
        "exercise" => new { title = $"Updated Exercise {updatedToken}" },
        "quiz" => new { title = $"Updated Quiz {updatedToken}" },
        "mock-exam" => new { title = $"Updated Exam {updatedToken}" },
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static async Task<int> CountLiveAsync(CodeBacDbContext db, string type, Guid id) => type switch
    {
        "subject" => await db.Subjects.AsNoTracking().CountAsync(x => x.Id == id && !x.IsDeleted),
        "unit" => await db.Units.AsNoTracking().WhereActive().CountAsync(x => x.Id == id),
        "lesson" => await db.Lessons.AsNoTracking().WhereActive().CountAsync(x => x.Id == id),
        "glossary" => await db.GlossaryTerms.AsNoTracking().CountAsync(x => x.Id == id && !x.IsDeleted),
        "resource" => await db.LearningResources.AsNoTracking().CountAsync(x => x.Id == id && !x.IsDeleted),
        "summary" => await db.Summaries.AsNoTracking().CountAsync(x => x.Id == id && !x.IsDeleted),
        "question" => await db.Questions.AsNoTracking().WhereActive().CountAsync(x => x.Id == id),
        "exercise" => await db.Exercises.AsNoTracking().WhereActive().CountAsync(x => x.Id == id),
        "quiz" => await db.Quizzes.AsNoTracking().WhereActive().CountAsync(x => x.Id == id),
        "mock-exam" => await db.MockExams.AsNoTracking().WhereActive().CountAsync(x => x.Id == id),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static string ExpectedUpdateHeadline(string type, string updatedToken) => type switch
    {
        "subject" => $"Updated Subject {updatedToken}",
        "unit" => $"Updated Unit {updatedToken}",
        "lesson" => $"Updated Lesson {updatedToken}",
        "glossary" => $"Updated Term {updatedToken}",
        "resource" => $"Updated Resource {updatedToken}",
        "summary" => $"Updated Summary {updatedToken}",
        "question" => $"Updated Question {updatedToken}?",
        "exercise" => $"Updated Exercise {updatedToken}",
        "quiz" => $"Updated Quiz {updatedToken}",
        "mock-exam" => $"Updated Exam {updatedToken}",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static object BuildDiffUpdatePayload(string type, string createToken, string updateToken) => type switch
    {
        "subject" => new { titleAr = $"مادة {createToken}", titleEn = $"Updated Subject {updateToken}" },
        "unit" => new { titleAr = $"وحدة {createToken}", titleEn = $"Updated Unit {updateToken}" },
        "lesson" => new { titleAr = $"درس {createToken}", titleEn = $"Updated Lesson {updateToken}" },
        "glossary" => new { termAr = $"مصطلح {createToken}", termEn = $"Updated Term {updateToken}" },
        "resource" => new { resourceType = "Article", title = $"Updated Resource {updateToken}" },
        "summary" => new { scope = "Lesson", content = $"Updated Summary {updateToken}" },
        "question" => new { questionType = "MultipleChoice", questionText = $"Updated Question {updateToken}?" },
        "exercise" => new { orderIndex = 1, title = $"Updated Exercise {updateToken}" },
        "quiz" => new { maxAttempts = 3, title = $"Updated Quiz {updateToken}" },
        "mock-exam" => new { durationMinutes = 45, title = $"Updated Exam {updateToken}" },
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static (string Field, string ExpectedBefore) ExpectedDiffChangedField(string type, string createToken) => type switch
    {
        "subject" => ("titleEn", $"Subject {createToken}"),
        "unit" => ("titleEn", $"Unit {createToken}"),
        "lesson" => ("titleEn", $"Lesson {createToken}"),
        "glossary" => ("termEn", $"Term {createToken}"),
        "resource" => ("title", $"Resource {createToken}"),
        "summary" => ("content", $"Summary {createToken}"),
        "question" => ("questionText", $"Question {createToken}?"),
        "exercise" => ("title", $"Exercise {createToken}"),
        "quiz" => ("title", $"Quiz {createToken}"),
        "mock-exam" => ("title", $"Exam {createToken}"),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static string ExpectedCreateHeadline(string type, string createToken) =>
        ExpectedDiffChangedField(type, createToken).ExpectedBefore;

    public static async Task<string?> ReadLiveHeadlineAsync(CodeBacDbContext db, string type, Guid id) => type switch
    {
        "subject" => await db.Subjects.AsNoTracking().Where(x => x.Id == id).Select(x => x.TitleEn).SingleAsync(),
        "unit" => await db.Units.AsNoTracking().Where(x => x.Id == id).Select(x => x.TitleEn).SingleAsync(),
        "lesson" => await db.Lessons.AsNoTracking().Where(x => x.Id == id).Select(x => x.TitleEn).SingleAsync(),
        "glossary" => await db.GlossaryTerms.AsNoTracking().Where(x => x.Id == id).Select(x => x.TermEn).SingleAsync(),
        "resource" => await db.LearningResources.AsNoTracking().Where(x => x.Id == id).Select(x => x.Title).SingleAsync(),
        "summary" => await db.Summaries.AsNoTracking().Where(x => x.Id == id).Select(x => x.Content).SingleAsync(),
        "question" => await db.Questions.AsNoTracking().Where(x => x.Id == id).Select(x => x.QuestionText).SingleAsync(),
        "exercise" => await db.Exercises.AsNoTracking().Where(x => x.Id == id).Select(x => x.Title).SingleAsync(),
        "quiz" => await db.Quizzes.AsNoTracking().Where(x => x.Id == id).Select(x => x.Title).SingleAsync(),
        "mock-exam" => await db.MockExams.AsNoTracking().Where(x => x.Id == id).Select(x => x.Title).SingleAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };
}

