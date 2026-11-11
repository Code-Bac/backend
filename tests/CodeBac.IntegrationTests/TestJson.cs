using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Shared JSON options for deserializing API responses in tests.
/// The API serializes enums as strings (JsonStringEnumConverter in Program.cs),
/// so test deserialization must use the same contract.
/// </summary>
public static class TestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}
