using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Persistence;

/// <summary>
/// Shared validation, snapshot parsing, and advisory-locked revision numbering
/// for <c>CONTENT_REVISIONS</c> (A8).
/// </summary>
public static class ContentRevisionHelper
{
    public static void EnsureValidEntityId(Guid? entityId)
    {
        if (entityId == Guid.Empty)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["entityId"] = ["EntityId cannot be Guid.Empty; use null for new content drafts."]
                });
        }
    }

    public static string NormalizeEntityType(string? entityType)
    {
        var normalized = entityType?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized switch
        {
            "subject" or "unit" or "lesson" or "glossary" or "resource" or "summary"
                or "question" or "exercise" or "quiz" or "mock-exam" => normalized,
            _ => throw new ConflictException(
                $"Unsupported entity type '{entityType}'. Supported: subject, unit, lesson, glossary, resource, summary, question, exercise, quiz, mock-exam.",
                ErrorCodes.UnsupportedEntityType)
        };
    }

    public static Dictionary<string, JsonElement> ValidateAndParseSnapshot(
        string entityType,
        string? snapshotJson,
        bool isNewContent)
    {
        var normalizedType = NormalizeEntityType(entityType);

        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            throw new ConflictException("Revision snapshot is empty.", ErrorCodes.InvalidSnapshot);
        }

        Dictionary<string, JsonElement>? fields;
        try
        {
            fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(snapshotJson, CodeBacJsonOptions.Default);
        }
        catch (JsonException ex)
        {
            throw new ConflictException($"Revision snapshot is not valid JSON: {ex.Message}", ErrorCodes.InvalidSnapshot);
        }

        if (fields is null || fields.Count == 0)
        {
            throw new ConflictException("Revision snapshot is empty.", ErrorCodes.InvalidSnapshot);
        }

        // Reject sentinel Guid.Empty on any parent reference field present in the snapshot.
        ValidateOptionalNonEmptyGuid(fields, "lessonId");
        ValidateOptionalNonEmptyGuid(fields, "unitId");

        if (isNewContent)
        {
            switch (normalizedType)
            {
                case "lesson":
                    RequireGuid(fields, "unitId");
                    RequireNonEmptyString(fields, "titleAr");
                    RequireNonEmptyString(fields, "titleEn");
                    break;
                case "exercise":
                    RequireGuid(fields, "lessonId");
                    RequireNonEmptyString(fields, "title");
                    RequireNonEmptyString(fields, "description");
                    break;
                case "question":
                    RequireGuid(fields, "lessonId");
                    RequireNonEmptyString(fields, "questionText");
                    ValidateQuestionOptions(fields);
                    break;
            }
        }

        return fields;
    }

    public static Task AcquireContentLockAsync(
        CodeBacDbContext db,
        string contentType,
        Guid? contentId,
        CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("AcquireContentLockAsync requires an active database transaction.");
        }

        EnsureValidEntityId(contentId);
        var normalizedType = NormalizeEntityType(contentType);
        var bucket = contentId.HasValue ? contentId.Value.ToString("N") : "new-content";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('rev:' || {normalizedType} || ':' || {bucket}));",
            ct);
    }

    public static async Task<int> AllocateNextRevisionNumberAsync(
        CodeBacDbContext db,
        string contentType,
        Guid? contentId,
        CancellationToken ct = default,
        Guid? excludeRevisionId = null)
    {
        var normalizedType = NormalizeEntityType(contentType);
        await AcquireContentLockAsync(db, normalizedType, contentId, ct);

        var maxRevision = await db.ContentRevisions
            .Where(r => r.EntityType == normalizedType
                        && r.EntityId == contentId
                        && r.Status != RevisionStatus.Draft
                        && (!excludeRevisionId.HasValue || r.Id != excludeRevisionId.Value))
            .Select(r => (int?)r.RevisionNumber)
            .MaxAsync(ct) ?? 0;

        return maxRevision + 1;
    }

    public static Guid RequireGuid(IReadOnlyDictionary<string, JsonElement> fields, string propertyName)
    {
        if (!fields.TryGetValue(propertyName, out var el) ||
            el.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(el.GetString(), out var parsed) ||
            parsed == Guid.Empty)
        {
            throw new ConflictException(
                $"Snapshot requires a valid non-empty '{propertyName}'.",
                ErrorCodes.InvalidSnapshot);
        }
        return parsed;
    }

    public static string RequireNonEmptyString(IReadOnlyDictionary<string, JsonElement> fields, string propertyName)
    {
        if (!fields.TryGetValue(propertyName, out var el) ||
            el.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(el.GetString()))
        {
            throw new ConflictException(
                $"Snapshot requires a non-empty '{propertyName}'.",
                ErrorCodes.InvalidSnapshot);
        }
        return el.GetString()!.Trim();
    }

    public static string? GetOptionalString(IReadOnlyDictionary<string, JsonElement> fields, string propertyName)
    {
        if (!fields.TryGetValue(propertyName, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            throw new ConflictException(
                $"Snapshot field '{propertyName}' must be a string.",
                ErrorCodes.InvalidSnapshot);
        }
        return el.GetString();
    }

    public static int? GetOptionalInt(IReadOnlyDictionary<string, JsonElement> fields, string propertyName)
    {
        if (!fields.TryGetValue(propertyName, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val) ? val : null;
    }

    private static void ValidateOptionalNonEmptyGuid(IReadOnlyDictionary<string, JsonElement> fields, string propertyName)
    {
        if (!fields.TryGetValue(propertyName, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (el.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(el.GetString(), out var parsed) ||
            parsed == Guid.Empty)
        {
            throw new ConflictException(
                $"Snapshot field '{propertyName}' must be a valid non-empty GUID.",
                ErrorCodes.InvalidSnapshot);
        }
    }

    private static void ValidateQuestionOptions(IReadOnlyDictionary<string, JsonElement> fields)
    {
        if (!fields.TryGetValue("options", out var optionsEl) ||
            optionsEl.ValueKind != JsonValueKind.Array ||
            optionsEl.GetArrayLength() < 2)
        {
            throw new ConflictException(
                "Question snapshot requires at least 2 options.",
                ErrorCodes.InvalidSnapshot);
        }

        var count = optionsEl.GetArrayLength();
        var hasStringItems = optionsEl[0].ValueKind == JsonValueKind.String;

        if (hasStringItems)
        {
            foreach (var item in optionsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                {
                    throw new ConflictException("Question options must be non-empty.", ErrorCodes.InvalidSnapshot);
                }
            }

            if (!fields.TryGetValue("correctIndex", out var idxEl) ||
                idxEl.ValueKind != JsonValueKind.Number ||
                !idxEl.TryGetInt32(out var correctIdx) ||
                correctIdx < 0 ||
                correctIdx >= count)
            {
                throw new ConflictException(
                    "Question snapshot requires a valid 'correctIndex' within options bounds.",
                    ErrorCodes.InvalidSnapshot);
            }
        }
        else
        {
            var correctCount = 0;
            foreach (var item in optionsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("optionText", out var textEl) ||
                    textEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(textEl.GetString()))
                {
                    throw new ConflictException("Question option objects must have non-empty 'optionText'.", ErrorCodes.InvalidSnapshot);
                }
                if (item.TryGetProperty("isCorrect", out var corrEl) && corrEl.ValueKind == JsonValueKind.True)
                {
                    correctCount++;
                }
            }
            if (correctCount != 1)
            {
                throw new ConflictException(
                    "Question snapshot options must have exactly one correct answer.",
                    ErrorCodes.InvalidSnapshot);
            }
        }
    }
}

