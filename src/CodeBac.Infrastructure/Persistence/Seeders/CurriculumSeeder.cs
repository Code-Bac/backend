using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Persistence.Seeders;

/// <summary>
/// Seeds the authored Secondary-1 curriculum (subject → units → lessons → exercises →
/// question bank → glossary → lesson quizzes) plus the milestone badge catalogue.
///
/// The operation is idempotent and safe to run concurrently:
///  • a transaction-scoped advisory lock serializes competing seeders;
///  • badges are matched by title;
///  • the curriculum is matched by the subject's natural key (<c>TitleEn</c>) and skipped
///    when the subject already exists, so re-runs never duplicate content.
/// </summary>
public static class CurriculumSeeder
{
    /// <summary>Natural key of the seeded subject.</summary>
    public const string SeedSubjectTitleEn = "Computer Science & IT — Secondary 1";

    private static readonly (int Threshold, string Title, BadgeLevel Level, string Description)[] Milestones =
    [
        (100, "Bronze Achiever", BadgeLevel.Bronze, "Awarded at 100 points."),
        (500, "Silver Striver", BadgeLevel.Silver, "Awarded at 500 points."),
        (1500, "Gold Performer", BadgeLevel.Gold, "Awarded at 1500 points."),
        (3000, "Platinum Master", BadgeLevel.Platinum, "Awarded at 3000 points.")
    ];

    public sealed record SeedResult(
        bool CurriculumSeeded,
        int BadgesAdded,
        int Units,
        int Lessons,
        int Exercises,
        int Questions,
        int GlossaryTerms);

    public static async Task<SeedResult> SeedAsync(
        CodeBacDbContext db,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        var content = CurriculumContent.Subject;
        Validate(content);

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (db.Database.IsRelational())
        {
            // Serialize concurrent startups/instances; released automatically at commit.
            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(hashtext('codebac:seed:curriculum'));", ct);
        }

        var badgesAdded = await SeedBadgesAsync(db, ct);

        var subjectExists = await db.Subjects
            .IgnoreQueryFilters()
            .AnyAsync(s => s.TitleEn == content.TitleEn, ct);

        if (subjectExists)
        {
            var backfilled = await BackfillAiLessonKeysAsync(db, content, ct);
            await tx.CommitAsync(ct);
            logger?.LogInformation(
                "Curriculum seed skipped: subject '{TitleEn}' already exists. Badges added: {BadgesAdded}. AiLessonKeys backfilled: {Backfilled}.",
                content.TitleEn, badgesAdded, backfilled);
            return new SeedResult(false, badgesAdded, 0, 0, 0, 0, 0);
        }

        var now = DateTime.UtcNow;

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = content.TitleAr,
            TitleEn = content.TitleEn,
            Description = content.Description,
            CreatedAt = now
        };
        db.Subjects.Add(subject);

        var unitCount = 0;
        var lessonCount = 0;
        var exerciseCount = 0;
        var questionCount = 0;
        var glossaryTermCount = 0;

        for (var unitIndex = 0; unitIndex < content.Units.Length; unitIndex++)
        {
            var unitDef = content.Units[unitIndex];
            var unit = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = unitDef.TitleAr,
                TitleEn = unitDef.TitleEn,
                Description = unitDef.Description,
                OrderIndex = unitIndex + 1,
                CreatedAt = now
            };
            db.Units.Add(unit);
            unitCount++;

            // Per-unit glossary; normalized columns are computed explicitly because no
            // interceptor/database trigger maintains them.
            var unitTerms = new List<GlossaryTerm>(unitDef.Glossary.Length);
            foreach (var termDef in unitDef.Glossary)
            {
                var term = new GlossaryTerm
                {
                    Id = Guid.NewGuid(),
                    TermAr = termDef.TermAr,
                    TermEn = termDef.TermEn,
                    DefinitionAr = termDef.DefinitionAr,
                    DefinitionEn = termDef.DefinitionEn,
                    TermArNormalized = ArabicTextNormalizer.Normalize(termDef.TermAr),
                    DefinitionArNormalized = ArabicTextNormalizer.Normalize(termDef.DefinitionAr),
                    CreatedAt = now
                };
                db.GlossaryTerms.Add(term);
                unitTerms.Add(term);
                glossaryTermCount++;
            }

            for (var lessonIndex = 0; lessonIndex < unitDef.Lessons.Length; lessonIndex++)
            {
                var lessonDef = unitDef.Lessons[lessonIndex];
                var lesson = new Lesson
                {
                    Id = Guid.NewGuid(),
                    UnitId = unit.Id,
                    TitleAr = lessonDef.TitleAr,
                    TitleEn = lessonDef.TitleEn,
                    Content = lessonDef.ContentMarkdown,
                    TextbookReference = lessonDef.TextbookReference,
                    AiLessonKey = lessonDef.AiLessonKey,
                    EstimatedDuration = lessonDef.EstimatedDuration,
                    OrderIndex = lessonIndex + 1,
                    CreatedAt = now
                };
                db.Lessons.Add(lesson);
                lessonCount++;

                db.LearningResources.Add(new LearningResource
                {
                    Id = Guid.NewGuid(),
                    LessonId = lesson.Id,
                    ResourceType = "video",
                    Url = $"https://example.com/codebac/videos/u{unitIndex + 1:00}l{lessonIndex + 1:00}",
                    Title = $"فيديو الدرس: {lessonDef.TitleAr}",
                    CreatedAt = now
                });

                foreach (var term in unitTerms)
                {
                    db.LessonGlossaryTerms.Add(new LessonGlossaryTerm
                    {
                        LessonId = lesson.Id,
                        TermId = term.Id
                    });
                }

                for (var exerciseIndex = 0; exerciseIndex < lessonDef.Exercises.Length; exerciseIndex++)
                {
                    var exerciseDef = lessonDef.Exercises[exerciseIndex];
                    var exercise = new Exercise
                    {
                        Id = Guid.NewGuid(),
                        LessonId = lesson.Id,
                        Title = exerciseDef.Title,
                        Description = exerciseDef.Description,
                        StarterCode = exerciseDef.StarterCode,
                        SolutionCode = exerciseDef.SolutionCode,
                        Difficulty = exerciseDef.Difficulty,
                        OrderIndex = exerciseIndex + 1,
                        CreatedAt = now
                    };
                    db.Exercises.Add(exercise);
                    exerciseCount++;

                    for (var caseIndex = 0; caseIndex < exerciseDef.TestCases.Length; caseIndex++)
                    {
                        var testCase = exerciseDef.TestCases[caseIndex];
                        db.ExerciseTestCases.Add(new ExerciseTestCase
                        {
                            Id = Guid.NewGuid(),
                            ExerciseId = exercise.Id,
                            Input = testCase.Input,
                            ExpectedOutput = testCase.ExpectedOutput,
                            IsHidden = testCase.IsHidden,
                            OrderIndex = caseIndex + 1,
                            CreatedAt = now
                        });
                    }

                    db.Hints.Add(new Hint
                    {
                        Id = Guid.NewGuid(),
                        ExerciseId = exercise.Id,
                        HintNumber = 1,
                        Content = exerciseDef.Hint1,
                        CreatedAt = now
                    });
                    db.Hints.Add(new Hint
                    {
                        Id = Guid.NewGuid(),
                        ExerciseId = exercise.Id,
                        HintNumber = 2,
                        Content = exerciseDef.Hint2,
                        CreatedAt = now
                    });
                }

                var questionIds = new List<Guid>(lessonDef.Questions.Length);
                foreach (var questionDef in lessonDef.Questions)
                {
                    var question = new Question
                    {
                        Id = Guid.NewGuid(),
                        LessonId = lesson.Id,
                        QuestionText = questionDef.Text,
                        QuestionType = "MultipleChoice",
                        Difficulty = questionDef.Difficulty,
                        TextbookReference = questionDef.TextbookReference,
                        Explanation = questionDef.Explanation,
                        CreatedAt = now
                    };

                    for (var optionIndex = 0; optionIndex < questionDef.Options.Length; optionIndex++)
                    {
                        question.Options.Add(new AnswerOption
                        {
                            Id = Guid.NewGuid(),
                            OptionText = questionDef.Options[optionIndex],
                            IsCorrect = optionIndex == questionDef.CorrectIndex,
                            CreatedAt = now
                        });
                    }

                    db.Questions.Add(question);
                    questionIds.Add(question.Id);
                    questionCount++;
                }

                // One quiz per lesson, with the full bank curated in difficulty order so
                // non-adaptive fallbacks still behave correctly.
                var quiz = new Quiz
                {
                    Id = Guid.NewGuid(),
                    LessonId = lesson.Id,
                    Title = $"اختبار: {lessonDef.TitleAr}",
                    MaxAttempts = 3,
                    ScorePolicy = "Highest",
                    CreatedAt = now
                };
                db.Quizzes.Add(quiz);

                for (var order = 0; order < questionIds.Count; order++)
                {
                    db.QuizQuestions.Add(new QuizQuestion
                    {
                        QuizId = quiz.Id,
                        QuestionId = questionIds[order],
                        OrderIndex = order + 1
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        logger?.LogInformation(
            "Curriculum seeded: {Units} units, {Lessons} lessons, {Exercises} exercises, {Questions} questions, {Terms} glossary terms, {Badges} badges added.",
            unitCount, lessonCount, exerciseCount, questionCount, glossaryTermCount, badgesAdded);

        return new SeedResult(
            true, badgesAdded, unitCount, lessonCount, exerciseCount, questionCount, glossaryTermCount);
    }

    /// <summary>
    /// Backfills <see cref="Lesson.AiLessonKey"/> for the existing seeded subject without
    /// overwriting admin-authored values. Only mapped lessons with a null/empty key are filled.
    /// </summary>
    private static async Task<int> BackfillAiLessonKeysAsync(
        CodeBacDbContext db,
        SeedSubject content,
        CancellationToken ct)
    {
        var mapped = content.Units
            .SelectMany(u => u.Lessons)
            .Where(l => !string.IsNullOrWhiteSpace(l.AiLessonKey))
            .GroupBy(l => l.TitleAr, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().AiLessonKey!, StringComparer.Ordinal);

        if (mapped.Count == 0)
        {
            return 0;
        }

        var subjectId = await db.Subjects
            .IgnoreQueryFilters()
            .Where(s => s.TitleEn == content.TitleEn)
            .Select(s => s.Id)
            .FirstOrDefaultAsync(ct);

        if (subjectId == Guid.Empty)
        {
            return 0;
        }

        var unitIds = await db.Units
            .IgnoreQueryFilters()
            .Where(u => u.SubjectId == subjectId)
            .Select(u => u.Id)
            .ToListAsync(ct);

        var lessons = await db.Lessons
            .IgnoreQueryFilters()
            .Where(l => unitIds.Contains(l.UnitId))
            .ToListAsync(ct);

        var updated = 0;
        foreach (var lesson in lessons)
        {
            if (!string.IsNullOrWhiteSpace(lesson.AiLessonKey))
            {
                continue;
            }

            if (mapped.TryGetValue(lesson.TitleAr, out var aiLessonKey))
            {
                lesson.AiLessonKey = aiLessonKey;
                updated++;
            }
        }

        if (updated > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return updated;
    }

    private static async Task<int> SeedBadgesAsync(CodeBacDbContext db, CancellationToken ct)
    {
        var existing = await db.Badges
            .Select(b => b.Title)
            .ToListAsync(ct);

        var added = 0;
        foreach (var (threshold, title, level, description) in Milestones)
        {
            if (existing.Contains(title))
            {
                continue;
            }

            db.Badges.Add(new Badge
            {
                Id = Guid.NewGuid(),
                Title = title,
                Description = description,
                Level = level,
                PointsThreshold = threshold,
                CreatedAt = DateTime.UtcNow
            });
            added++;
        }

        return added;
    }

    private static void Validate(SeedSubject subject)
    {
        if (subject.Units.Length != 13)
        {
            throw new InvalidOperationException(
                $"Curriculum must contain exactly 13 units; found {subject.Units.Length}.");
        }

        foreach (var unit in subject.Units)
        {
            if (unit.Lessons.Length != 3)
            {
                throw new InvalidOperationException(
                    $"Unit '{unit.TitleEn}' must contain exactly 3 lessons; found {unit.Lessons.Length}.");
            }

            if (unit.Glossary.Length == 0)
            {
                throw new InvalidOperationException($"Unit '{unit.TitleEn}' has no glossary terms.");
            }

            foreach (var lesson in unit.Lessons)
            {
                if (lesson.Exercises.Length is < 1 or > 2)
                {
                    throw new InvalidOperationException(
                        $"Lesson '{lesson.TitleEn}' must contain 1–2 exercises; found {lesson.Exercises.Length}.");
                }

                foreach (var exercise in lesson.Exercises)
                {
                    if (exercise.TestCases.Length != 2
                        || exercise.TestCases.Count(t => t.IsHidden) != 1
                        || exercise.TestCases.Count(t => !t.IsHidden) != 1)
                    {
                        throw new InvalidOperationException(
                            $"Exercise '{exercise.Title}' must have exactly 1 visible + 1 hidden test case.");
                    }

                    if (string.IsNullOrWhiteSpace(exercise.SolutionCode))
                    {
                        throw new InvalidOperationException($"Exercise '{exercise.Title}' has no solution code.");
                    }
                }

                var byTier = lesson.Questions
                    .GroupBy(q => q.Difficulty)
                    .ToDictionary(g => g.Key, g => g.Count());

                foreach (var tier in new[] { "Easy", "Medium", "Hard" })
                {
                    if (!byTier.TryGetValue(tier, out var count) || count != 5)
                    {
                        throw new InvalidOperationException(
                            $"Lesson '{lesson.TitleEn}' must have exactly 5 {tier} questions; found {(count == 0 ? 0 : count)}.");
                    }
                }

                foreach (var question in lesson.Questions)
                {
                    if (question.Options.Length != 4)
                    {
                        throw new InvalidOperationException(
                            $"Question in '{lesson.TitleEn}' must have exactly 4 options.");
                    }

                    if (question.CorrectIndex is < 0 or > 3)
                    {
                        throw new InvalidOperationException(
                            $"Question in '{lesson.TitleEn}' has an out-of-range correct index.");
                    }
                }
            }
        }
    }
}
