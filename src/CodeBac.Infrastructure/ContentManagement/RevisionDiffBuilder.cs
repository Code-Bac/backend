using System.Text.Json;
using CodeBac.Application.DTOs.Review;

namespace CodeBac.Infrastructure.ContentManagement;

/// <summary>
/// Computes field-level diffs between a published live entity snapshot and a proposed revision snapshot.
/// Omitted properties on partial-update patches are not emitted as removed.
/// </summary>
public static class RevisionDiffBuilder
{
    public static IReadOnlyList<RevisionFieldDiffDto> BuildDiff(string? publishedJson, string proposedJson)
    {
        if (string.IsNullOrWhiteSpace(proposedJson))
        {
            return [];
        }

        JsonDocument? proposedDoc = null;
        JsonDocument? publishedDoc = null;
        try
        {
            try
            {
                proposedDoc = JsonDocument.Parse(proposedJson);
            }
            catch (JsonException)
            {
                return [];
            }

            if (proposedDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var proposedProps = proposedDoc.RootElement.EnumerateObject()
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToList();

            if (string.IsNullOrWhiteSpace(publishedJson))
            {
                return proposedProps
                    .Select(p => new RevisionFieldDiffDto(p.Name, "added", null, p.Value.Clone()))
                    .ToList();
            }

            try
            {
                publishedDoc = JsonDocument.Parse(publishedJson);
            }
            catch (JsonException)
            {
                return proposedProps
                    .Select(p => new RevisionFieldDiffDto(p.Name, "added", null, p.Value.Clone()))
                    .ToList();
            }

            if (publishedDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return proposedProps
                    .Select(p => new RevisionFieldDiffDto(p.Name, "added", null, p.Value.Clone()))
                    .ToList();
            }

            var publishedRoot = publishedDoc.RootElement;
            var diffs = new List<RevisionFieldDiffDto>(proposedProps.Count);

            foreach (var prop in proposedProps)
            {
                if (!publishedRoot.TryGetProperty(prop.Name, out var oldVal))
                {
                    diffs.Add(new RevisionFieldDiffDto(prop.Name, "added", null, prop.Value.Clone()));
                }
                else if (!JsonElementsEqual(oldVal, prop.Value))
                {
                    diffs.Add(new RevisionFieldDiffDto(prop.Name, "changed", oldVal.Clone(), prop.Value.Clone()));
                }
            }

            return diffs;
        }
        finally
        {
            proposedDoc?.Dispose();
            publishedDoc?.Dispose();
        }
    }

    private static bool JsonElementsEqual(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var aCount = 0;
                foreach (var prop in a.EnumerateObject())
                {
                    aCount++;
                    if (!b.TryGetProperty(prop.Name, out var bVal) || !JsonElementsEqual(prop.Value, bVal))
                    {
                        return false;
                    }
                }

                var bCount = 0;
                foreach (var _ in b.EnumerateObject())
                {
                    bCount++;
                }

                return aCount == bCount;
            }
            case JsonValueKind.Array:
            {
                var aLen = a.GetArrayLength();
                if (aLen != b.GetArrayLength())
                {
                    return false;
                }

                for (var i = 0; i < aLen; i++)
                {
                    if (!JsonElementsEqual(a[i], b[i]))
                    {
                        return false;
                    }
                }

                return true;
            }
            case JsonValueKind.String:
                return string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal);
            case JsonValueKind.Number:
                if (a.TryGetDecimal(out var decA) && b.TryGetDecimal(out var decB))
                {
                    return decA == decB;
                }
                return a.GetDouble().Equals(b.GetDouble());
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return true;
            default:
                return string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal);
        }
    }
}

