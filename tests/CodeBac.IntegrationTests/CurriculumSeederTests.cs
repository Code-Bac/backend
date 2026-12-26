using CodeBac.Application.Common;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Persistence.Seeders;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Acceptance tests for Sprint 6 curriculum seeding: full content shape, adaptive
/// eligibility, glossary normalization and idempotency against the live database.
/// </summary>
public class CurriculumSeederTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CurriculumSeederTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDbContext()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    [Fact]
    public async Task SeedAsync_SeedsFullCurriculum_AndIsIdempotent()
    {
        await using var db = GetDbContext();

        await CurriculumSeeder.SeedAsync(db);

        var subject = await db.Subjects
            .AsNoTracking()
            .SingleAsync(s => s.TitleEn == CurriculumSeeder.SeedSubjectTitleEn);

        var unitIds = await db.Units
            .AsNoTracking()
            .Where(u => u.SubjectId == subject.Id)
            .Select(u => u.Id)
            .ToListAsync();
        unitIds.Should().HaveCount(13);

        var lessons = await db.Lessons
            .AsNoTracking()
            .Where(l => unitIds.Contains(l.UnitId))
            .Select(l => l.Id)
            .ToListAsync();
        lessons.Should().HaveCount(39);

        var exercises = await db.Exercises
            .AsNoTracking()
            .Where(e => lessons.Contains(e.LessonId))
            .Select(e => e.Id)
            .ToListAsync();
        exercises.Should().HaveCount(39);

        var questions = await db.Questions
            .AsNoTracking()
            .Where(q => lessons.Contains(q.LessonId))
            .Select(q => new { q.Id, q.LessonId, q.Difficulty })
            .ToListAsync();
        questions.Should().HaveCount(585);

        var questionIds = questions.Select(q => q.Id).ToList();

        // Every lesson has 5 questions per difficulty tier (Easy, Medium, Hard).
        foreach (var lessonId in lessons)
        {
            var byTier = questions.Where(q => q.LessonId == lessonId)
                .GroupBy(q => q.Difficulty)
                .ToDictionary(g => g.Key, g => g.Count());

            byTier.Should().ContainKey("Easy").WhoseValue.Should().Be(5);
            byTier.Should().ContainKey("Medium").WhoseValue.Should().Be(5);
            byTier.Should().ContainKey("Hard").WhoseValue.Should().Be(5);
        }

        var optionCount = await db.AnswerOptions
            .AsNoTracking()
            .CountAsync(o => questionIds.Contains(o.QuestionId));
        optionCount.Should().Be(585 * 4);

        (await db.Quizzes.AsNoTracking().CountAsync(q => lessons.Contains(q.LessonId))).Should().Be(39);
        (await db.QuizQuestions.AsNoTracking().CountAsync(qq => questionIds.Contains(qq.QuestionId))).Should().Be(585);
        (await db.LearningResources.AsNoTracking().CountAsync(r => lessons.Contains(r.LessonId) && r.ResourceType == "video")).Should().Be(39);

        var linkedTermIds = await db.LessonGlossaryTerms
            .AsNoTracking()
            .Where(l => lessons.Contains(l.LessonId))
            .Select(l => l.TermId)
            .Distinct()
            .ToListAsync();

        var glossary = await db.GlossaryTerms
            .AsNoTracking()
            .Where(t => linkedTermIds.Contains(t.Id))
            .ToListAsync();
        glossary.Should().HaveCount(65);
        glossary.Should().OnlyContain(t =>
            t.TermArNormalized == ArabicTextNormalizer.Normalize(t.TermAr)
            && t.DefinitionArNormalized == ArabicTextNormalizer.Normalize(t.DefinitionAr)
            && t.TermArNormalized.Length > 0
            && t.DefinitionArNormalized.Length > 0);

        var links = await db.LessonGlossaryTerms
            .AsNoTracking()
            .CountAsync(l => lessons.Contains(l.LessonId));
        links.Should().Be(39 * 5);

        // Second run must be a no-op: identical entity counts and no duplicate subject.
        var secondRun = await CurriculumSeeder.SeedAsync(db);
        secondRun.CurriculumSeeded.Should().BeFalse();

        (await db.Subjects.CountAsync(s => s.TitleEn == CurriculumSeeder.SeedSubjectTitleEn)).Should().Be(1);
        (await db.Units.CountAsync(u => u.SubjectId == subject.Id)).Should().Be(13);
        (await db.Lessons.CountAsync(l => unitIds.Contains(l.UnitId))).Should().Be(39);
        (await db.Questions.CountAsync(q => lessons.Contains(q.LessonId))).Should().Be(585);
        (await db.GlossaryTerms.CountAsync(t => linkedTermIds.Contains(t.Id))).Should().Be(65);
    }

    [Fact]
    public async Task SeedAsync_PopulatesAiLessonKeysFromCuratedMapping_AndBackfillsSafely()
    {
        var expected = new Dictionary<string, string>
        {
            ["الدرس الأول: مكونات الحاسب"] = "بنية الكمبيوتر",
            ["الدرس الأول: وظائف نظام التشغيل"] = "برامج الكمبيوتر",
            ["الدرس الثاني: تمثيل النصوص"] = "التمثيل الرقمي للأحرف",
            ["الدرس الأول: أنواع الشبكات وأجهزتها"] = "شبكات الكمبيوتر",
            ["الدرس الثاني: البروتوكولات"] = "بروتوكول الاتصال",
            ["الدرس الأول: المصادقة وكلمات المرور القوية"] = "التهديدات والتدابير المضادة في أمن المعلومات [2]",
            ["الدرس الثاني: الملكية الفكرية وحقوق النشر والانتحال"] = "حقوق الملكية الفكرية",
            ["الدرس الثاني: الخوارزميات والمخططات الانسيابية"] = "الخوارزميات"
        };

        await using var db = GetDbContext();
        await CurriculumSeeder.SeedAsync(db);

        var subject = await db.Subjects.AsNoTracking()
            .SingleAsync(s => s.TitleEn == CurriculumSeeder.SeedSubjectTitleEn);
        var unitIds = await db.Units.AsNoTracking()
            .Where(u => u.SubjectId == subject.Id)
            .Select(u => u.Id)
            .ToListAsync();
        var lessons = await db.Lessons.AsNoTracking()
            .Where(l => unitIds.Contains(l.UnitId))
            .ToListAsync();

        lessons.Should().HaveCount(39);
        var mapped = lessons
            .Where(l => !string.IsNullOrWhiteSpace(l.AiLessonKey))
            .ToDictionary(l => l.TitleAr, l => l.AiLessonKey!);
        mapped.Should().BeEquivalentTo(expected);
        lessons.Count(l => l.AiLessonKey is null).Should().Be(31);

        // When the sibling AI repo is checked out, assert every mapped key is an exact chunks.json title.
        var repoRoot = FindRepoRoot();
        var chunksPath = Path.GetFullPath(Path.Combine(repoRoot, "..", "codebac-ai-newwww", "chunks.json"));
        if (File.Exists(chunksPath))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(chunksPath));
            var chunkTitles = doc.RootElement.EnumerateArray()
                .Select(e => e.TryGetProperty("lesson", out var prop) ? prop.GetString() : null)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToHashSet(StringComparer.Ordinal);

            mapped.Values.Should().OnlyContain(key => chunkTitles.Contains(key));
        }

        var overridden = lessons.Single(l => l.TitleAr == "الدرس الأول: مكونات الحاسب");
        var toBackfill = lessons.Single(l => l.TitleAr == "الدرس الأول: وظائف نظام التشغيل");
        var originalOverride = overridden.AiLessonKey;
        var originalBackfill = toBackfill.AiLessonKey;

        try
        {
            await db.Lessons
                .Where(l => l.Id == overridden.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.AiLessonKey, "admin-custom-key"));
            await db.Lessons
                .Where(l => l.Id == toBackfill.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.AiLessonKey, (string?)null));
            db.ChangeTracker.Clear();

            var rerun = await CurriculumSeeder.SeedAsync(db);
            rerun.CurriculumSeeded.Should().BeFalse("the seeded subject already exists");

            var reloaded = await db.Lessons.AsNoTracking()
                .Where(l => l.Id == overridden.Id || l.Id == toBackfill.Id)
                .ToDictionaryAsync(l => l.Id);

            reloaded[overridden.Id].AiLessonKey.Should().Be("admin-custom-key",
                "seeding must never overwrite admin-authored AiLessonKey values");
            reloaded[toBackfill.Id].AiLessonKey.Should().Be("برامج الكمبيوتر",
                "a null AiLessonKey on the existing seeded subject must be backfilled");
        }
        finally
        {
            await db.Lessons
                .Where(l => l.Id == overridden.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.AiLessonKey, originalOverride));
            await db.Lessons
                .Where(l => l.Id == toBackfill.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.AiLessonKey, originalBackfill));
            db.ChangeTracker.Clear();
        }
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

    [Fact]
    public async Task SeedAsync_SeedsMilestoneBadges_Idempotently()
    {
        await using var db = GetDbContext();

        string[] seededTitles = ["Bronze Achiever", "Silver Striver", "Gold Performer", "Platinum Master"];

        await CurriculumSeeder.SeedAsync(db);
        var seededIds = await db.Badges
            .AsNoTracking()
            .Where(b => seededTitles.Contains(b.Title))
            .Select(b => b.Id)
            .ToListAsync();
        seededIds.Should().NotBeEmpty("the four milestone badges must exist after seeding");

        var secondRun = await CurriculumSeeder.SeedAsync(db);
        secondRun.BadgesAdded.Should().Be(0, "a second run must not insert milestone badges");

        var seededIdsAfter = await db.Badges
            .AsNoTracking()
            .Where(b => seededTitles.Contains(b.Title))
            .Select(b => b.Id)
            .ToListAsync();
        seededIdsAfter.Should().BeEquivalentTo(seededIds);

        var titles = await db.Badges.AsNoTracking().Select(b => b.Title).ToListAsync();
        titles.Should().Contain(seededTitles);
    }

    [Fact]
    public async Task Seed_StillPasses_AfterAlignment()
    {
        await using var db = GetDbContext();

        await CurriculumSeeder.SeedAsync(db);

        var subject = await db.Subjects.AsNoTracking().SingleAsync(s => s.TitleEn == CurriculumSeeder.SeedSubjectTitleEn);
        var unitIds = await db.Units.AsNoTracking()
            .Where(u => u.SubjectId == subject.Id)
            .Select(u => u.Id)
            .ToListAsync();
        unitIds.Should().HaveCount(13);

        var lessons = await db.Lessons.AsNoTracking()
            .Where(l => unitIds.Contains(l.UnitId))
            .ToListAsync();
        lessons.Should().HaveCount(39);
        lessons.Should().AllSatisfy(l =>
        {
            l.TextbookReference.Should().BeNull();
            l.EstimatedDuration.Should().BeNull();
        });

        var lessonIds = lessons.Select(l => l.Id).ToList();
        var questions = await db.Questions.AsNoTracking()
            .Where(q => lessonIds.Contains(q.LessonId))
            .ToListAsync();
        questions.Should().HaveCount(585);
        questions.Should().AllSatisfy(q => q.TextbookReference.Should().BeNull());

        var exercises = await db.Exercises.AsNoTracking()
            .Where(e => lessonIds.Contains(e.LessonId))
            .ToListAsync();
        exercises.Should().NotBeEmpty();
        exercises.Should().AllSatisfy(e => e.Difficulty.Should().BeNull());
    }
}
