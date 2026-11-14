using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Support;

/// <summary>
/// Seeds a representative sample curriculum on first startup in Development so the API is
/// immediately explorable (Sprint 6 seed scaffolding). Runs only when the SUBJECTS table is
/// empty — production and Neon test data are never touched.
///
/// The full Secondary-1 curriculum (13 units) follows this exact pattern: add more units,
/// lessons, exercises (with test cases + 1–2 hints) and question banks per lesson.
/// </summary>
public static class DevelopmentDataSeeder
{
    public static async Task SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        if (await db.Subjects.AnyAsync())
        {
            return;
        }

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مقدمة في البرمجة بلغة بايثون",
            TitleEn = "Introduction to Python Programming",
            Description = "Sample curriculum for local development and pilot testing.",
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);

        // Milestone badges (Task BE-16 thresholds) — guard on existence so re-seeding
        // after partial data never duplicates badge definitions.
        var existingBadges = await db.Badges
            .Select(b => b.Title)
            .ToListAsync();
        foreach (var (threshold, title, level) in MilestoneBadgeService.Milestones)
        {
            if (!existingBadges.Contains(title))
            {
                db.Badges.Add(new Badge
                {
                    Id = Guid.NewGuid(),
                    Title = title,
                    Description = $"Awarded at {threshold} points.",
                    Level = Enum.Parse<BadgeLevel>(level),
                    PointsThreshold = threshold,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        for (var unitIndex = 1; unitIndex <= 2; unitIndex++)
        {
            var unit = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = $"الوحدة {unitIndex}: أساسيات بايثون",
                TitleEn = $"Unit {unitIndex}: Python Basics",
                Description = "Sample unit seeded for development.",
                OrderIndex = unitIndex,
                CreatedAt = DateTime.UtcNow
            };
            db.Units.Add(unit);

            for (var lessonIndex = 1; lessonIndex <= 2; lessonIndex++)
            {
                var lesson = SeedLesson(unit, lessonIndex);
                db.Lessons.Add(lesson);

                var exercise = SeedExercise(lesson, $"print loop {unitIndex}-{lessonIndex}");
                db.Exercises.Add(exercise);

                db.ExerciseTestCases.Add(new ExerciseTestCase
                {
                    ExerciseId = exercise.Id,
                    Input = string.Empty,
                    ExpectedOutput = "1 2 3",
                    IsHidden = false,
                    OrderIndex = 1,
                    CreatedAt = DateTime.UtcNow
                });
                db.ExerciseTestCases.Add(new ExerciseTestCase
                {
                    ExerciseId = exercise.Id,
                    Input = string.Empty,
                    ExpectedOutput = "1 2 3",
                    IsHidden = true,
                    OrderIndex = 2,
                    CreatedAt = DateTime.UtcNow
                });

                db.Hints.Add(new Hint
                {
                    ExerciseId = exercise.Id,
                    HintNumber = 1,
                    Content = "Conceptual nudge: a `for` loop with `range` iterates a fixed number of times.",
                    CreatedAt = DateTime.UtcNow
                });
                db.Hints.Add(new Hint
                {
                    ExerciseId = exercise.Id,
                    HintNumber = 2,
                    Content = "Structural hint: `for i in range(1, 4): print(i, end=\" \")` prints 1 2 3.",
                    CreatedAt = DateTime.UtcNow
                });

                SeedQuestions(db, lesson, $"U{unitIndex}L{lessonIndex}");
            }
        }

        await db.SaveChangesAsync();
        Console.WriteLine("[DevelopmentDataSeeder] Seeded sample curriculum (1 subject, 2 units, 4 lessons, 4 exercises, 20 questions).");
    }

    private static Lesson SeedLesson(Unit unit, int lessonIndex) => new()
    {
        Id = Guid.NewGuid(),
        UnitId = unit.Id,
        TitleAr = $"الدرس {lessonIndex}: المتغيرات والطباعة",
        TitleEn = $"Lesson {lessonIndex}: Variables and Printing",
        Content = "# Lesson content (Markdown)\n\n" +
                  "This sample lesson was seeded for local development.\n\n" +
                  "- Variables store values\n" +
                  "- `print()` writes to the console",
        OrderIndex = lessonIndex,
        CreatedAt = DateTime.UtcNow
    };

    private static Exercise SeedExercise(Lesson lesson, string description) => new()
    {
        Id = Guid.NewGuid(),
        LessonId = lesson.Id,
        Title = "Print numbers 1 to 3",
        Description = $"Sample exercise ({description}): print the numbers 1, 2 and 3 on one line separated by spaces.",
        StarterCode = "# Print the numbers 1..3 separated by spaces\n",
        SolutionCode = "for i in range(1, 4):\n    print(i, end=\" \")",
        OrderIndex = 1,
        CreatedAt = DateTime.UtcNow
    };

    private static void SeedQuestions(CodeBacDbContext db, Lesson lesson, string tag)
    {
        // 2 Easy + 2 Medium + 1 Hard so the adaptive allocator (MinimumBankPerTier default 5
        // across the pool) still falls back gracefully in a small dev bank.
        string[] difficulties = ["Easy", "Easy", "Medium", "Medium", "Hard"];
        for (var i = 0; i < difficulties.Length; i++)
        {
            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = lesson.Id,
                QuestionText = $"[{tag}] Which built-in function prints a value to the console?",
                QuestionType = "MultipleChoice",
                Difficulty = difficulties[i],
                Explanation = "`print()` writes values to standard output.",
                CreatedAt = DateTime.UtcNow
            };
            foreach (var (optionIndex, isCorrect) in new[] { (0, true), (1, false), (2, false), (3, false) })
            {
                question.Options.Add(new AnswerOption
                {
                    Id = Guid.NewGuid(),
                    OptionText = optionIndex == 0 ? "print()" : $"wrong option {optionIndex}",
                    IsCorrect = isCorrect,
                    CreatedAt = DateTime.UtcNow
                });
            }
            db.Questions.Add(question);
        }
    }
}
