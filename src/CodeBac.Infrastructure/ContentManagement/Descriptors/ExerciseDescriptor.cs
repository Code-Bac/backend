using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>exercise</c> coding tasks and nested <see cref="ExerciseTestCase"/> collections.
/// </summary>
public sealed class ExerciseDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "lessonId",
        "title",
        "description",
        "starterCode",
        "solutionCode",
        "difficulty",
        "orderIndex",
        "testCases"
    };

    private static readonly IReadOnlySet<string> AllowedTestCaseFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "input",
        "expectedOutput",
        "isHidden",
        "orderIndex"
    };

    private sealed record ParsedTestCase(string Input, string ExpectedOutput, bool IsHidden, int OrderIndex);

    public string CanonicalType => "exercise";

    public IReadOnlyCollection<string> Aliases => ["exercises"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var (fields, testCases) = ValidateAndParse(snapshotJson, isCreate: true);

        var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
        var lessonExists = await db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
        if (!lessonExists)
        {
            throw new NotFoundException("Lesson", lessonId);
        }

        var nextOrder = SnapshotValidator.GetOptionalInt(fields, "orderIndex", min: 0)
            ?? ((await db.Exercises.Where(e => e.LessonId == lessonId).MaxAsync(e => (int?)e.OrderIndex, ct)) ?? 0) + 1;

        var solutionCode = fields.ContainsKey("solutionCode")
            ? SnapshotValidator.RequireString(fields, "solutionCode", allowEmpty: true)
            : string.Empty;

        var exercise = new Exercise
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            Title = SnapshotValidator.RequireString(fields, "title"),
            Description = SnapshotValidator.RequireString(fields, "description"),
            StarterCode = SnapshotValidator.GetOptionalString(fields, "starterCode", allowWhitespace: true) ?? string.Empty,
            SolutionCode = solutionCode,
            Difficulty = SnapshotValidator.GetOptionalString(fields, "difficulty", maxLength: 50),
            OrderIndex = nextOrder,
            CreatedAt = now
        };

        db.Exercises.Add(exercise);
        if (testCases is not null)
        {
            AddTestCases(db, exercise.Id, testCases, now);
        }

        return exercise.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var (fields, testCases) = ValidateAndParse(snapshotJson, isCreate: false);

        var exercise = await db.Exercises
            .WhereActive()
            .Include(e => e.TestCases)
            .FirstOrDefaultAsync(e => e.Id == entityId, ct)
            ?? throw new NotFoundException("Exercise", entityId);

        if (fields.ContainsKey("lessonId"))
        {
            var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
            var lessonExists = await db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
            if (!lessonExists)
            {
                throw new NotFoundException("Lesson", lessonId);
            }
            exercise.LessonId = lessonId;
        }

        if (fields.ContainsKey("title"))
        {
            exercise.Title = SnapshotValidator.RequireString(fields, "title");
        }

        if (fields.ContainsKey("description"))
        {
            exercise.Description = SnapshotValidator.RequireString(fields, "description");
        }

        if (fields.ContainsKey("starterCode"))
        {
            exercise.StarterCode = SnapshotValidator.GetOptionalString(fields, "starterCode", allowWhitespace: true);
        }

        if (fields.ContainsKey("solutionCode"))
        {
            exercise.SolutionCode = SnapshotValidator.RequireString(fields, "solutionCode", allowEmpty: true);
        }

        if (fields.ContainsKey("difficulty"))
        {
            exercise.Difficulty = SnapshotValidator.GetOptionalString(fields, "difficulty", maxLength: 50);
        }

        if (fields.ContainsKey("orderIndex"))
        {
            exercise.OrderIndex = SnapshotValidator.RequireInt(fields, "orderIndex", min: 0);
        }

        if (testCases is not null)
        {
            db.ExerciseTestCases.RemoveRange(exercise.TestCases);
            AddTestCases(db, exercise.Id, testCases, now);
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Exercises, includePublished, includeDeleted)
            .Select(e => new AdminContentItemDto(
                e.Id,
                CanonicalType,
                e.Title,
                e.IsDeleted ? "deleted" : "published",
                e.IsDeleted,
                e.DeletedAt,
                e.DeletedBy,
                null,
                null,
                e.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "title");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Exercises.AsNoTracking().WhereActive().AnyAsync(e => e.Id == entityId, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Exercises, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Exercises, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Exercises.AsNoTracking()
            .WhereActive()
            .Where(e => e.Id == entityId)
            .Select(e => new
            {
                e.LessonId,
                e.Title,
                e.Description,
                e.StarterCode,
                e.SolutionCode,
                e.Difficulty,
                e.OrderIndex,
                TestCases = e.TestCases
                    .OrderBy(tc => tc.OrderIndex)
                    .ThenBy(tc => tc.Id)
                    .Select(tc => new
                    {
                        tc.Input,
                        tc.ExpectedOutput,
                        tc.IsHidden,
                        tc.OrderIndex
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static (Dictionary<string, JsonElement> Fields, IReadOnlyList<ParsedTestCase>? TestCases) ValidateAndParse(
        string? snapshotJson,
        bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("lessonId"))
        {
            SnapshotValidator.RequireGuid(fields, "lessonId");
        }

        if (isCreate || fields.ContainsKey("title"))
        {
            SnapshotValidator.RequireString(fields, "title", maxLength: 200);
        }

        if (isCreate || fields.ContainsKey("description"))
        {
            SnapshotValidator.RequireString(fields, "description", maxLength: 8000);
        }

        SnapshotValidator.GetOptionalString(fields, "starterCode", maxLength: 65536, allowWhitespace: true);

        if (fields.ContainsKey("solutionCode"))
        {
            SnapshotValidator.RequireString(fields, "solutionCode", maxLength: 65536, allowEmpty: true);
        }

        SnapshotValidator.GetOptionalString(fields, "difficulty", maxLength: 50);

        if (fields.ContainsKey("orderIndex"))
        {
            SnapshotValidator.RequireInt(fields, "orderIndex", min: 0);
        }

        IReadOnlyList<ParsedTestCase>? testCases = null;
        if (fields.ContainsKey("testCases"))
        {
            testCases = ParseTestCases(fields);
        }

        return (fields, testCases);
    }

    private static IReadOnlyList<ParsedTestCase> ParseTestCases(IReadOnlyDictionary<string, JsonElement> fields)
    {
        var arr = SnapshotValidator.RequireArray(fields, "testCases", minLength: 1);
        var count = arr.GetArrayLength();
        if (count > 50)
        {
            throw SnapshotValidator.Fail("testCases", "Exercise testCases cannot exceed 50 items.");
        }
        var list = new List<ParsedTestCase>(count);

        for (var i = 0; i < count; i++)
        {
            var obj = SnapshotValidator.ValidateNestedObject(arr[i], $"testCases[{i}]", AllowedTestCaseFields);
            var input = SnapshotValidator.RequireString(obj, "input", allowEmpty: true);
            var expectedOutput = SnapshotValidator.RequireString(obj, "expectedOutput", allowEmpty: true);
            var isHidden = SnapshotValidator.GetOptionalBool(obj, "isHidden") ?? false;
            var orderIndex = SnapshotValidator.GetOptionalInt(obj, "orderIndex", min: 0) ?? (i + 1);
            list.Add(new ParsedTestCase(input, expectedOutput, isHidden, orderIndex));
        }

        return list;
    }

    private static void AddTestCases(
        CodeBacDbContext db,
        Guid exerciseId,
        IReadOnlyList<ParsedTestCase> testCases,
        DateTime now)
    {
        foreach (var tc in testCases)
        {
            db.ExerciseTestCases.Add(new ExerciseTestCase
            {
                Id = Guid.NewGuid(),
                ExerciseId = exerciseId,
                Input = tc.Input,
                ExpectedOutput = tc.ExpectedOutput,
                IsHidden = tc.IsHidden,
                OrderIndex = tc.OrderIndex,
                CreatedAt = now
            });
        }
    }
}

