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
