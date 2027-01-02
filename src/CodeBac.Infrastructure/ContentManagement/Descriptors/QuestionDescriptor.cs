using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>question</c> items, validating and atomically replacing <see cref="AnswerOption"/> rows.
/// </summary>
public sealed class QuestionDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "lessonId",
        "questionText",
        "questionType",
        "difficulty",
        "explanation",
        "textbookReference",
        "options",
        "correctIndex"
    };

    private static readonly IReadOnlySet<string> AllowedOptionObjectFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "optionText",
        "isCorrect"
    };

    private sealed record ParsedOption(string Text, bool IsCorrect);

    public string CanonicalType => "question";

    public IReadOnlyCollection<string> Aliases => ["questions"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var (fields, parsedOptions) = ValidateAndParse(snapshotJson, isCreate: true);

        var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
        await EnsureActiveLessonExistsAsync(db, lessonId, ct);

        var question = new Question
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            QuestionText = SnapshotValidator.RequireString(fields, "questionText"),
            QuestionType = QuestionTypes.Normalize(SnapshotValidator.GetOptionalString(fields, "questionType")),
            Difficulty = DifficultyNormalizer.NormalizeOptional(SnapshotValidator.GetOptionalString(fields, "difficulty")) ?? "Medium",
            Explanation = SnapshotValidator.GetOptionalString(fields, "explanation", allowWhitespace: true),
            TextbookReference = SnapshotValidator.GetOptionalString(fields, "textbookReference", maxLength: 200, allowWhitespace: true),
            CreatedAt = now
        };

        db.Questions.Add(question);
        AddOptions(db, question.Id, parsedOptions!, now);

        return question.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var (fields, parsedOptions) = ValidateAndParse(snapshotJson, isCreate: false);

        var question = await db.Questions
            .WhereActive()
            .Include(q => q.Options)
            .FirstOrDefaultAsync(q => q.Id == entityId, ct)
            ?? throw new NotFoundException("Question", entityId);

        if (fields.ContainsKey("lessonId"))
        {
            var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
            await EnsureActiveLessonExistsAsync(db, lessonId, ct);
            question.LessonId = lessonId;
        }

        if (fields.ContainsKey("questionText"))
        {
            question.QuestionText = SnapshotValidator.RequireString(fields, "questionText");
        }

        if (fields.ContainsKey("questionType"))
        {
            question.QuestionType = QuestionTypes.Normalize(SnapshotValidator.RequireString(fields, "questionType"));
        }

        if (fields.ContainsKey("difficulty"))
        {
            question.Difficulty = DifficultyNormalizer.NormalizeOptional(SnapshotValidator.RequireString(fields, "difficulty")) ?? "Medium";
        }

        if (fields.ContainsKey("explanation"))
        {
            question.Explanation = SnapshotValidator.GetOptionalString(fields, "explanation", allowWhitespace: true);
        }

        if (fields.ContainsKey("textbookReference"))
        {
            question.TextbookReference = SnapshotValidator.GetOptionalString(
                fields, "textbookReference", maxLength: 200, allowWhitespace: true);
        }

        if (parsedOptions is not null)
        {
            db.AnswerOptions.RemoveRange(question.Options);
            AddOptions(db, question.Id, parsedOptions, now);
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Questions, includePublished, includeDeleted)
            .Select(q => new AdminContentItemDto(
                q.Id,
                CanonicalType,
                q.QuestionText.Length <= 120 ? q.QuestionText : q.QuestionText.Substring(0, 120),
                q.IsDeleted ? "deleted" : "published",
                q.IsDeleted,
                q.DeletedAt,
                q.DeletedBy,
                null,
                null,
                q.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "questionText");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Questions.AsNoTracking().WhereActive().AnyAsync(q => q.Id == entityId, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Questions, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Questions, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Questions.AsNoTracking()
            .WhereActive()
            .Where(q => q.Id == entityId)
            .Select(q => new
            {
                q.LessonId,
                q.QuestionText,
                q.QuestionType,
                q.Difficulty,
                q.Explanation,
                q.TextbookReference,
                Options = q.Options
                    .OrderBy(o => o.CreatedAt)
                    .ThenBy(o => o.Id)
                    .Select(o => new
                    {
                        o.OptionText,
                        o.IsCorrect
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static (Dictionary<string, JsonElement> Fields, IReadOnlyList<ParsedOption>? Options) ValidateAndParse(
        string? snapshotJson,
        bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("lessonId"))
        {
            SnapshotValidator.RequireGuid(fields, "lessonId");
        }

        if (isCreate || fields.ContainsKey("questionText"))
        {
            SnapshotValidator.RequireString(fields, "questionText", maxLength: 4000);
        }

        if (fields.ContainsKey("questionType"))
        {
            var qType = SnapshotValidator.RequireString(fields, "questionType", maxLength: 50);
            if (!QuestionTypes.TryNormalize(qType, out _))
            {
                throw SnapshotValidator.Fail("questionType", "Field 'questionType' must be MultipleChoice or TrueFalse.");
            }
        }

        if (fields.ContainsKey("difficulty"))
        {
            var diff = SnapshotValidator.RequireString(fields, "difficulty", maxLength: 50);
            if (DifficultyNormalizer.NormalizeOptional(diff) is null)
            {
                throw SnapshotValidator.Fail("difficulty", "Field 'difficulty' must be Easy, Medium, or Hard.");
            }
        }

        SnapshotValidator.GetOptionalString(fields, "explanation", maxLength: 4000, allowWhitespace: true);
        SnapshotValidator.GetOptionalString(fields, "textbookReference", maxLength: 200, allowWhitespace: true);

        IReadOnlyList<ParsedOption>? parsedOptions = null;
        if (isCreate || fields.ContainsKey("options"))
        {
            parsedOptions = ParseOptions(fields);
        }
        else if (fields.ContainsKey("correctIndex"))
        {
            throw SnapshotValidator.Fail("correctIndex", "Field 'correctIndex' requires 'options' to be supplied.");
        }

        return (fields, parsedOptions);
    }

    private static IReadOnlyList<ParsedOption> ParseOptions(IReadOnlyDictionary<string, JsonElement> fields)
    {
        var optionsEl = SnapshotValidator.RequireArray(fields, "options", minLength: 2);
        var count = optionsEl.GetArrayLength();
        if (count > 6)
        {
            throw SnapshotValidator.Fail("options", "Question options cannot exceed 6 items.");
        }
        var isStringFormat = optionsEl[0].ValueKind == JsonValueKind.String;

        if (isStringFormat)
        {
            var correctIndex = SnapshotValidator.RequireInt(fields, "correctIndex", min: 0, max: count - 1);
            var parsed = new List<ParsedOption>(count);
            for (var i = 0; i < count; i++)
            {
                var item = optionsEl[i];
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                {
                    throw SnapshotValidator.Fail($"options[{i}]", "Question options must be non-empty strings.");
                }
                parsed.Add(new ParsedOption(item.GetString()!.Trim(), i == correctIndex));
            }
            return parsed;
        }

        if (fields.ContainsKey("correctIndex"))
        {
            throw SnapshotValidator.Fail(
                "correctIndex",
                "Field 'correctIndex' cannot be combined with object-format 'options'.");
        }

        var objectOptions = new List<ParsedOption>(count);
        var correctCount = 0;
        for (var i = 0; i < count; i++)
        {
            var obj = SnapshotValidator.ValidateNestedObject(optionsEl[i], $"options[{i}]", AllowedOptionObjectFields);
            var text = SnapshotValidator.RequireString(obj, "optionText");
            var isCorrect = SnapshotValidator.GetOptionalBool(obj, "isCorrect") ?? false;
            if (isCorrect)
            {
                correctCount++;
            }
            objectOptions.Add(new ParsedOption(text, isCorrect));
        }

        if (correctCount != 1)
        {
            throw SnapshotValidator.Fail("options", "Question options must have exactly one correct answer.");
        }

        return objectOptions;
    }

    private static void AddOptions(
        CodeBacDbContext db,
        Guid questionId,
        IReadOnlyList<ParsedOption> options,
        DateTime now)
    {
        foreach (var opt in options)
        {
            db.AnswerOptions.Add(new AnswerOption
            {
                Id = Guid.NewGuid(),
                QuestionId = questionId,
                OptionText = opt.Text,
                IsCorrect = opt.IsCorrect,
                CreatedAt = now
            });
        }
    }

    private static async Task EnsureActiveLessonExistsAsync(CodeBacDbContext db, Guid lessonId, CancellationToken ct)
    {
        var exists = await db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
        if (!exists)
        {
            throw new NotFoundException("Lesson", lessonId);
        }
    }
}

