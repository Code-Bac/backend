using System.Text.Json;
using CodeBac.Application.Common;

namespace CodeBac.Infrastructure.ContentManagement;

/// <summary>
/// Strict JSON snapshot parser and field validator for content governance descriptors.
/// Throws <see cref="ValidationAppException"/> (<c>400 VALIDATION_ERROR</c>) on any structural or domain failure.
/// </summary>
public static class SnapshotValidator
{
    private const int MaxSnapshotBytes = 256 * 1024;
    private const int MaxGuidListCount = 200;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow
    };

    public static Dictionary<string, JsonElement> ParseAndValidateObject(
        string? snapshotJson,
        IReadOnlySet<string> allowedFields,
        bool requireAtLeastOneField = true)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            throw Fail("snapshot", "Snapshot JSON is required.");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(snapshotJson) > MaxSnapshotBytes)
        {
            throw Fail("snapshot", $"Snapshot JSON cannot exceed {MaxSnapshotBytes / 1024} KB.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(snapshotJson, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw Fail("snapshot", $"Snapshot is not valid JSON: {ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Fail("snapshot", "Snapshot must be a JSON object.");
            }

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!allowedFields.Contains(prop.Name))
                {
                    throw Fail(prop.Name, $"Unknown snapshot field '{prop.Name}'.");
                }

                if (!fields.TryAdd(prop.Name, prop.Value.Clone()))
                {
                    throw Fail(prop.Name, $"Duplicate snapshot field '{prop.Name}'.");
                }
            }

            if (requireAtLeastOneField && fields.Count == 0)
            {
                throw Fail("snapshot", "Snapshot must contain at least one field.");
            }

            return fields;
        }
    }

    public static Guid RequireGuid(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        if (!fields.TryGetValue(name, out var el))
        {
            throw Fail(name, $"Field '{name}' is required.");
        }

        return ParseNonEmptyGuid(el, name);
    }

    public static Guid? GetOptionalGuid(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        if (!fields.TryGetValue(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ParseNonEmptyGuid(el, name);
    }

    public static string RequireString(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        int? maxLength = null,
        bool allowEmpty = false)
    {
        if (!fields.TryGetValue(name, out var el))
        {
            throw Fail(name, $"Field '{name}' is required.");
        }

        return ParseString(el, name, maxLength, allowEmpty);
    }

    public static string? GetOptionalString(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        int? maxLength = null,
        bool allowWhitespace = false)
    {
        if (!fields.TryGetValue(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ParseString(el, name, maxLength, allowWhitespace);
    }

    public static int RequireInt(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        int? min = null,
        int? max = null)
    {
        if (!fields.TryGetValue(name, out var el))
        {
            throw Fail(name, $"Field '{name}' is required.");
        }

        return ParseInt(el, name, min, max);
    }

    public static int? GetOptionalInt(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        int? min = null,
        int? max = null)
    {
        if (!fields.TryGetValue(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ParseInt(el, name, min, max);
    }

    public static bool? GetOptionalBool(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        if (!fields.TryGetValue(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Fail(name, $"Field '{name}' must be a boolean.");
        }

        return el.GetBoolean();
    }

    public static string RequireAbsoluteHttpUrl(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        var raw = RequireString(fields, name);
        ValidateAbsoluteHttpUrl(raw, name);
        return raw;
    }

    public static string? GetOptionalAbsoluteHttpUrl(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        var raw = GetOptionalString(fields, name);
        if (raw is null)
        {
            return null;
        }

        ValidateAbsoluteHttpUrl(raw, name);
        return raw;
    }

    public static TEnum RequireEnum<TEnum>(IReadOnlyDictionary<string, JsonElement> fields, string name)
        where TEnum : struct, Enum
    {
        var raw = RequireString(fields, name);
        return ParseEnum<TEnum>(raw, name);
    }

    public static TEnum? GetOptionalEnum<TEnum>(IReadOnlyDictionary<string, JsonElement> fields, string name)
        where TEnum : struct, Enum
    {
        var raw = GetOptionalString(fields, name);
        return raw is null ? null : ParseEnum<TEnum>(raw, name);
    }

    public static IReadOnlyList<Guid> RequireDistinctGuidList(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        bool allowEmpty = false)
    {
        if (!fields.TryGetValue(name, out var el))
        {
            throw Fail(name, $"Field '{name}' is required.");
        }

        return ParseDistinctGuidList(el, name, allowEmpty);
    }

    public static IReadOnlyList<Guid>? GetOptionalDistinctGuidList(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        bool allowEmpty = false)
    {
        if (!fields.TryGetValue(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ParseDistinctGuidList(el, name, allowEmpty);
    }

    public static JsonElement RequireArray(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        int minLength = 1)
    {
        if (!fields.TryGetValue(name, out var el))
        {
            throw Fail(name, $"Field '{name}' is required.");
        }

        if (el.ValueKind != JsonValueKind.Array)
        {
            throw Fail(name, $"Field '{name}' must be an array.");
        }

        if (el.GetArrayLength() < minLength)
        {
            throw Fail(name, $"Field '{name}' must contain at least {minLength} item(s).");
        }

        return el;
    }

    public static Dictionary<string, JsonElement> ValidateNestedObject(
        JsonElement element,
        string fieldPath,
        IReadOnlySet<string> allowedFields)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Fail(fieldPath, $"Element in '{fieldPath}' must be a JSON object.");
        }

        var nested = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject())
        {
            if (!allowedFields.Contains(prop.Name))
            {
                throw Fail($"{fieldPath}.{prop.Name}", $"Unknown field '{prop.Name}'.");
            }

            if (!nested.TryAdd(prop.Name, prop.Value))
            {
                throw Fail($"{fieldPath}.{prop.Name}", $"Duplicate field '{prop.Name}'.");
            }
        }

        return nested;
    }

    public static ValidationAppException Fail(string field, string message) =>
        new(
            message,
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [field] = [message]
            },
            ErrorCodes.ValidationError);

    private static Guid ParseNonEmptyGuid(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(el.GetString(), out var parsed) ||
            parsed == Guid.Empty)
        {
            throw Fail(name, $"Field '{name}' must be a valid non-empty GUID.");
        }

        return parsed;
    }

    private static string ParseString(JsonElement el, string name, int? maxLength, bool allowEmpty)
    {
        if (el.ValueKind != JsonValueKind.String)
        {
            throw Fail(name, $"Field '{name}' must be a string.");
        }

        var raw = el.GetString() ?? string.Empty;
        var value = allowEmpty ? raw : raw.Trim();

        if (!allowEmpty && string.IsNullOrWhiteSpace(value))
        {
            throw Fail(name, $"Field '{name}' must not be empty.");
        }

        if (maxLength.HasValue && value.Length > maxLength.Value)
        {
            throw Fail(name, $"Field '{name}' must not exceed {maxLength.Value} characters.");
        }

        return value;
    }

    private static int ParseInt(JsonElement el, string name, int? min, int? max)
    {
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var value))
        {
            throw Fail(name, $"Field '{name}' must be a 32-bit integer.");
        }

        if (min.HasValue && value < min.Value)
        {
            throw Fail(name, $"Field '{name}' must be at least {min.Value}.");
        }

        if (max.HasValue && value > max.Value)
        {
            throw Fail(name, $"Field '{name}' must be at most {max.Value}.");
        }

        return value;
    }

    private static void ValidateAbsoluteHttpUrl(string raw, string name)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw Fail(name, $"Field '{name}' must be a valid http or https URL.");
        }
    }

    private static TEnum ParseEnum<TEnum>(string raw, string name)
        where TEnum : struct, Enum
    {
        if (int.TryParse(raw, out _) || !Enum.TryParse<TEnum>(raw, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
        {
            var valid = string.Join(", ", Enum.GetNames<TEnum>());
            throw Fail(name, $"Field '{name}' must be one of: {valid}.");
        }

        return parsed;
    }

    private static IReadOnlyList<Guid> ParseDistinctGuidList(JsonElement el, string name, bool allowEmpty)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            throw Fail(name, $"Field '{name}' must be an array of GUIDs.");
        }

        var count = el.GetArrayLength();
        if (!allowEmpty && count == 0)
        {
            throw Fail(name, $"Field '{name}' must contain at least one ID.");
        }

        if (count > MaxGuidListCount)
        {
            throw Fail(name, $"Field '{name}' cannot contain more than {MaxGuidListCount} IDs.");
        }

        var seen = new HashSet<Guid>();
        var list = new List<Guid>(count);
        for (var i = 0; i < count; i++)
        {
            var itemId = ParseNonEmptyGuid(el[i], $"{name}[{i}]");
            if (!seen.Add(itemId))
            {
                throw Fail(name, $"Field '{name}' contains duplicate ID '{itemId}'.");
            }
            list.Add(itemId);
        }

        return list;
    }
}

