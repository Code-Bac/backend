using System.Text;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Persistence.Seeders;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class QuestionBankImporterTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public QuestionBankImporterTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImportFromStreamAsync_FiltersFirstSec_ClampsLessons_AndIsIdempotent()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var subjectTitle = $"QB Synthetic {Guid.NewGuid():N}";
        var lessonsByUnit = await SeedIsolatedSubjectAsync(db, subjectTitle);

        const string payload = """
            [
              {
                "grade": "first",
                "unit": 1,
                "lesson": null,
                "question_type": "mcq",
                "question": "ما هي الوحدة الأساسية للمعلومات؟",
                "options": ["البت", "البايت", "الميجابايت", "الجيجابايت"],
                "correct_answer": "البت",
                "explanation": "البت هو أصغر وحدة.",
                "status": "approved"
              },
              {
                "grade": "first",
                "unit": 6,
                "lesson": 10,
                "question_type": "true_false",
                "question": "تساعد شبكات الحاسب على مشاركة الموارد.",
                "options": ["صح", "خطأ"],
                "correct_answer": "صح",
                "explanation": "نعم، هذا من أهم أغراض الشبكات.",
                "status": "approved"
              },
              {
                "grade": "first",
                "unit": 1,
                "lesson": null,
                "question_type": "mcq",
                "question": "ما هي   الوحدة الأساسية للمعلومات؟",
                "options": ["البت", "البايت"],
                "correct_answer": "البت",
                "status": "approved"
              },
              {
                "grade": "second",
                "unit": 1,
                "lesson": 1,
                "question_type": "mcq",
                "question": "سؤال تانية ثانوي يجب استبعاده",
                "options": ["أ", "ب"],
                "correct_answer": "أ",
                "status": "approved"
              },
              {
                "grade": "first",
                "unit": 1,
                "lesson": 1,
                "question_type": "mcq",
                "question": "سؤال غير معتمد",
                "options": ["أ", "ب"],
                "correct_answer": "أ",
                "status": "pending"
              },
              {
                "grade": "first",
                "unit": 1,
                "lesson": 1,
                "question_type": "mcq",
                "question": "سؤال إجابته غير مطابقة",
                "options": ["أ", "ب"],
                "correct_answer": "ج",
                "status": "approved"
              },
              {
                "grade": "first",
                "unit": 1,
                "lesson": 1,
                "question_type": "mcq",
                "question": "سؤال بخيار واحد",
                "options": ["أ"],
                "correct_answer": "أ",
                "status": "approved"
              },
              {
                "grade": "first",
                "unit": 99,
                "lesson": 2,
                "question_type": "mcq",
                "question": "سؤال بوحدة غير موجودة",
                "options": ["أ", "ب"],
                "correct_answer": "أ",
                "status": "approved"
              }
            ]
            """;

        await using (var s1 = new MemoryStream(Encoding.UTF8.GetBytes(payload)))
        {
            var first = await QuestionBankImporter.ImportFromStreamAsync(db, s1, subjectTitleEn: subjectTitle);
            first.Imported.Should().Be(2);
            first.OptionsAdded.Should().Be(6);
            first.SkippedDuplicates.Should().Be(1);
            first.SkippedGrade.Should().Be(1);
            first.SkippedUnmappedLesson.Should().Be(1);
            first.UnmappedKeys.Should().Equal("unit:99,lesson:2");
            first.SkippedInvalid.Should().Be(3);
        }

        var allLessonIds = lessonsByUnit.Values.SelectMany(x => x).ToList();
        var importedQuestions = await db.Questions
            .AsNoTracking()
            .Include(q => q.Options)
            .Where(q => allLessonIds.Contains(q.LessonId))
            .ToListAsync();

        importedQuestions.Should().HaveCount(2);

        var unitExamMcq = importedQuestions.Single(q => q.QuestionType == "MultipleChoice");
        unitExamMcq.LessonId.Should().Be(lessonsByUnit[1][0]);
        unitExamMcq.TextbookReference.Should().Be("Unit 1 Exam Bank");
        unitExamMcq.Difficulty.Should().Be("Medium");
        unitExamMcq.Options.Should().HaveCount(4);
        unitExamMcq.Options.Should().ContainSingle(o => o.IsCorrect && o.OptionText == "البت");

        var clampedTf = importedQuestions.Single(q => q.QuestionType == "TrueFalse");
        clampedTf.LessonId.Should().Be(lessonsByUnit[6][2], "lesson 10 on a 3-lesson unit must clamp to lesson 3");
        clampedTf.TextbookReference.Should().Be("Unit 6, Lesson 10");
        clampedTf.Options.Should().HaveCount(2);
        clampedTf.Options.Should().ContainSingle(o => o.IsCorrect && o.OptionText == "صح");

        // Second run must be a complete no-op
        await using (var s2 = new MemoryStream(Encoding.UTF8.GetBytes(payload)))
        {
            var second = await QuestionBankImporter.ImportFromStreamAsync(db, s2, subjectTitleEn: subjectTitle);
            second.Imported.Should().Be(0);
            second.SkippedDuplicates.Should().Be(3);
            second.SkippedGrade.Should().Be(1);
            second.SkippedUnmappedLesson.Should().Be(1);
            second.SkippedInvalid.Should().Be(3);
        }
    }

    [Fact]
    public async Task ImportFromFileAsync_RealQuestionBankSnapshot_ImportsCleanlyWhenPresent()
    {
        var repoRoot = FindRepoRoot();
        var bankPath = Path.GetFullPath(Path.Combine(repoRoot, "..", "question-generation", "questions_all.json"));
        if (!File.Exists(bankPath))
        {
            // Sibling question-generation folder is absent in CI; skip gracefully.
            return;
        }

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var subjectTitle = $"QB Real {Guid.NewGuid():N}";
        var lessonsByUnit = await SeedIsolatedSubjectAsync(db, subjectTitle);

        var first = await QuestionBankImporter.ImportFromFileAsync(db, bankPath, subjectTitleEn: subjectTitle);
        first.Imported.Should().Be(3698);
        first.SkippedDuplicates.Should().Be(11);
        first.SkippedGrade.Should().Be(7862);
        first.SkippedUnmappedLesson.Should().Be(0);
        first.SkippedInvalid.Should().Be(0);
        first.UnmappedKeys.Should().BeEmpty();

        var allLessonIds = lessonsByUnit.Values.SelectMany(x => x).ToList();
        var dbCount = await db.Questions.AsNoTracking().CountAsync(q => allLessonIds.Contains(q.LessonId));
        dbCount.Should().Be(3698);

        var invalidOptionQuestions = await db.Questions
            .AsNoTracking()
            .Where(q => allLessonIds.Contains(q.LessonId))
            .Where(q => q.Options.Count < 2 || q.Options.Count(o => o.IsCorrect) != 1)
            .CountAsync();
        invalidOptionQuestions.Should().Be(0);

        // Idempotent second run
        var second = await QuestionBankImporter.ImportFromFileAsync(db, bankPath, subjectTitleEn: subjectTitle);
        second.Imported.Should().Be(0);
        second.SkippedDuplicates.Should().Be(3709);
    }

    private static async Task<Dictionary<int, List<Guid>>> SeedIsolatedSubjectAsync(
        CodeBacDbContext db,
        string subjectTitle)
    {
        var now = DateTime.UtcNow;
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة بنك الأسئلة",
            TitleEn = subjectTitle,
            CreatedAt = now
        };
        db.Subjects.Add(subject);

        var result = new Dictionary<int, List<Guid>>();
        for (var u = 1; u <= 13; u++)
        {
            var unit = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = $"وحدة {u}",
                TitleEn = $"Unit {u}",
                OrderIndex = u,
                CreatedAt = now
            };
            db.Units.Add(unit);

            var lessonIds = new List<Guid>(3);
            for (var l = 1; l <= 3; l++)
            {
                var lesson = new Lesson
                {
                    Id = Guid.NewGuid(),
                    UnitId = unit.Id,
                    TitleAr = $"درس {u}-{l}",
                    TitleEn = $"Lesson {u}-{l}",
                    Content = "Lesson content placeholder for isolated question bank importer tests.",
                    OrderIndex = l,
                    CreatedAt = now
                };
                db.Lessons.Add(lesson);
                lessonIds.Add(lesson.Id);
            }

            result[u] = lessonIds;
        }

        await db.SaveChangesAsync();
        return result;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CodeBac.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root (CodeBac.slnx).");
    }
}

