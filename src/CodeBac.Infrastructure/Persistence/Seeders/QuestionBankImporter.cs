using System.Text.Json;
using System.Text.Json.Serialization;
using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Persistence.Seeders;

/// <summary>
/// Opt-in, idempotent importer for the AI team's validated First-Secondary question bank
/// (<c>questions_all.json</c>). Secondary 2 rows remain excluded per DEF-2.
/// </summary>
public static class QuestionBankImporter
{
    private const int BatchSize = 500;
    private const int MaxQuestionTextLength = 2000;
    private const int MaxTextbookRefLength = 200;
    private const int MinOptions = 2;
    private const int MaxOptions = 6;
    private const int MaxUnmappedKeysLogged = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public sealed record ImportResult(
        int Imported,
        int SkippedDuplicates,
        int SkippedGrade,
        int SkippedUnmappedLesson,
        int SkippedInvalid,
        int OptionsAdded,
        IReadOnlyList<string> UnmappedKeys);

    public static async Task<ImportResult> ImportFromFileAsync(
        CodeBacDbContext db,
        string jsonFilePath,
        ILogger? logger = null,
        string? subjectTitleEn = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonFilePath);
        await using var stream = File.OpenRead(jsonFilePath);
        return await ImportFromStreamAsync(db, stream, logger, subjectTitleEn, ct);
    }

    public static async Task<ImportResult> ImportFromStreamAsync(
        CodeBacDbContext db,
        Stream jsonStream,
        ILogger? logger = null,
        string? subjectTitleEn = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jsonStream);

        var items = await JsonSerializer.DeserializeAsync<List<RawQuestionBankItem>>(jsonStream, JsonOptions, ct);
        if (items is null || items.Count == 0)
        {
            return new ImportResult(0, 0, 0, 0, 0, 0, []);
        }

        var targetSubjectTitle = string.IsNullOrWhiteSpace(subjectTitleEn)
            ? CurriculumSeeder.SeedSubjectTitleEn
            : subjectTitleEn.Trim();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (db.Database.IsRelational())
        {
            await db.AcquireAdvisoryLockAsync($"codebac:seed:question_bank:{targetSubjectTitle}", ct);
        }

        var subject = await db.Subjects
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.TitleEn == targetSubjectTitle, ct);

        if (subject is null)
        {
            logger?.LogWarning(
                "Question bank import skipped: active subject '{SubjectTitle}' not found.",
                targetSubjectTitle);
            await tx.CommitAsync(ct);
            return new ImportResult(0, 0, 0, 0, 0, 0, []);
        }

        var units = await db.Units
            .AsNoTracking()
            .WhereActive()
            .Where(u => u.SubjectId == subject.Id)
            .OrderBy(u => u.OrderIndex)
            .ThenBy(u => u.Id)
            .Select(u => new { u.Id, u.OrderIndex })
            .ToListAsync(ct);

        if (units.Count == 0)
        {
            logger?.LogWarning(
                "Question bank import skipped: subject '{SubjectTitle}' has no active units.",
                targetSubjectTitle);
            await tx.CommitAsync(ct);
            return new ImportResult(0, 0, 0, 0, 0, 0, []);
        }

        var unitIds = units.Select(u => u.Id).ToList();
        var unitLessons = await db.Lessons
            .AsNoTracking()
            .WhereActive()
            .Where(l => unitIds.Contains(l.UnitId))
            .OrderBy(l => l.OrderIndex)
            .ThenBy(l => l.Id)
            .Select(l => new { l.Id, l.UnitId })
            .ToListAsync(ct);

        var lessonsByUnitId = unitLessons
            .GroupBy(l => l.UnitId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());

        var lessonsByUnitOrder = new Dictionary<int, IReadOnlyList<Guid>>();
        foreach (var unit in units)
        {
            if (lessonsByUnitId.TryGetValue(unit.Id, out var ids) && ids.Count > 0)
            {
                lessonsByUnitOrder[unit.OrderIndex] = ids;
            }
        }

        var allLessonIds = lessonsByUnitOrder.Values.SelectMany(x => x).ToList();
        var existingQuestions = await db.Questions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(q => allLessonIds.Contains(q.LessonId))
            .Select(q => new { q.LessonId, q.QuestionText })
            .ToListAsync(ct);

        var seenKeys = new HashSet<(Guid LessonId, string NormalizedText)>(existingQuestions.Count);
        foreach (var existing in existingQuestions)
        {
            var norm = NormalizeText(existing.QuestionText);
            if (!string.IsNullOrEmpty(norm))
            {
                seenKeys.Add((existing.LessonId, norm));
            }
        }

        var now = DateTime.UtcNow;
        var imported = 0;
        var skippedDuplicates = 0;
        var skippedGrade = 0;
        var skippedUnmappedLesson = 0;
        var skippedInvalid = 0;
        var optionsAdded = 0;
        var unmappedKeys = new HashSet<string>(StringComparer.Ordinal);
        var pendingBatch = new List<Question>(BatchSize);

        foreach (var item in items)
        {
            if (item is null)
            {
                skippedInvalid++;
                continue;
            }

            if (!string.Equals(item.Grade?.Trim(), "first", StringComparison.OrdinalIgnoreCase))
            {
                skippedGrade++;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(item.Status) &&
                !string.Equals(item.Status.Trim(), "approved", StringComparison.OrdinalIgnoreCase))
            {
                skippedInvalid++;
                continue;
            }

            if (item.Unit is null || !lessonsByUnitOrder.TryGetValue(item.Unit.Value, out var targetLessons))
            {
                skippedUnmappedLesson++;
                if (unmappedKeys.Count < MaxUnmappedKeysLogged)
                {
                    unmappedKeys.Add($"unit:{item.Unit?.ToString() ?? "null"},lesson:{item.Lesson?.ToString() ?? "null"}");
                }
                continue;
            }

            var questionText = item.Question?.Trim();
            if (string.IsNullOrEmpty(questionText) || questionText.Length > MaxQuestionTextLength)
            {
                skippedInvalid++;
                continue;
            }

            var options = ParseOptions(item.Options);
            if (options is null)
            {
                skippedInvalid++;
                continue;
            }

            var correctIndex = FindCorrectIndex(options, item.CorrectAnswer);
            if (correctIndex < 0)
            {
                skippedInvalid++;
                continue;
            }

            var clampedIndex = Math.Clamp(item.Lesson ?? 1, 1, targetLessons.Count);
            var targetLessonId = targetLessons[clampedIndex - 1];

            var normalizedQuestion = NormalizeText(questionText);
            if (!seenKeys.Add((targetLessonId, normalizedQuestion)))
            {
                skippedDuplicates++;
                continue;
            }

            var questionType = QuestionTypes.Normalize(item.QuestionType);

            var textbookRef = item.Lesson.HasValue
                ? $"Unit {item.Unit.Value}, Lesson {item.Lesson.Value}"
                : $"Unit {item.Unit.Value} Exam Bank";
            if (textbookRef.Length > MaxTextbookRefLength)
            {
                textbookRef = textbookRef[..MaxTextbookRefLength];
            }

            var question = new Question
            {
                Id = Guid.NewGuid(),
                LessonId = targetLessonId,
                QuestionText = questionText,
                QuestionType = questionType,
                Difficulty = "Medium",
                TextbookReference = textbookRef,
                Explanation = string.IsNullOrWhiteSpace(item.Explanation) ? null : item.Explanation.Trim(),
                CreatedAt = now
            };

            for (var i = 0; i < options.Count; i++)
            {
                question.Options.Add(new AnswerOption
                {
                    Id = Guid.NewGuid(),
                    OptionText = options[i],
                    IsCorrect = i == correctIndex,
                    CreatedAt = now
                });
            }

            pendingBatch.Add(question);
            imported++;
            optionsAdded += options.Count;

            if (pendingBatch.Count >= BatchSize)
            {
                db.Questions.AddRange(pendingBatch);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                pendingBatch.Clear();
            }
        }

        if (pendingBatch.Count > 0)
        {
            db.Questions.AddRange(pendingBatch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            pendingBatch.Clear();
        }

        await tx.CommitAsync(ct);

        var unmappedList = unmappedKeys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        logger?.LogInformation(
            "Question bank import finished for '{SubjectTitle}': imported={Imported}, options={Options}, skipped_duplicate={Duplicates}, skipped_grade={SkippedGrade}, skipped_unmapped_lesson={SkippedUnmappedLesson}, skipped_invalid={Invalid}, unmapped_keys={UnmappedKeys}.",
            targetSubjectTitle,
            imported,
            optionsAdded,
            skippedDuplicates,
            skippedGrade,
            skippedUnmappedLesson,
            skippedInvalid,
            unmappedList.Count > 0 ? string.Join("; ", unmappedList) : "none");

        return new ImportResult(
            imported,
            skippedDuplicates,
            skippedGrade,
            skippedUnmappedLesson,
            skippedInvalid,
            optionsAdded,
            unmappedList);
    }

    private static List<string>? ParseOptions(IReadOnlyList<string?>? rawOptions)
    {
        if (rawOptions is null || rawOptions.Count < MinOptions || rawOptions.Count > MaxOptions)
        {
            return null;
        }

        var cleaned = new List<string>(rawOptions.Count);
        foreach (var opt in rawOptions)
        {
            var trimmed = opt?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return null;
            }
            cleaned.Add(trimmed);
        }

        return cleaned;
    }

    private static int FindCorrectIndex(IReadOnlyList<string> options, string? rawAnswer)
    {
        var answer = rawAnswer?.Trim();
        if (string.IsNullOrEmpty(answer))
        {
            return -1;
        }

        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i], answer, StringComparison.Ordinal))
            {
                return i;
            }
        }

        var normalizedAnswer = NormalizeText(answer);
        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(NormalizeText(options[i]), normalizedAnswer, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static string NormalizeText(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class RawQuestionBankItem
    {
        [JsonPropertyName("grade")]
        public string? Grade { get; set; }

        [JsonPropertyName("unit")]
        public int? Unit { get; set; }

        [JsonPropertyName("lesson")]
        public int? Lesson { get; set; }

        [JsonPropertyName("question_type")]
        public string? QuestionType { get; set; }

        [JsonPropertyName("question")]
        public string? Question { get; set; }

        [JsonPropertyName("options")]
        public List<string?>? Options { get; set; }

        [JsonPropertyName("correct_answer")]
        public string? CorrectAnswer { get; set; }

        [JsonPropertyName("explanation")]
        public string? Explanation { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }
    }
}
