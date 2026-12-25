using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Polly;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Shared bounded parser and Polly property keys for upstream AI error responses.
/// </summary>
public static class AiErrorParser
{
    public const int MaxErrorBodyBytes = 8192;
    public const int MaxReasonLength = 64;

    /// <summary>
    /// Per-request attempt timeout passed inside Polly's <see cref="ResilienceContext"/>
    /// so timeouts are owned by Polly and properly feed retries and circuit breakers.
    /// </summary>
    public static readonly ResiliencePropertyKey<TimeSpan> RequestTimeoutKey = new("CodeBac.Ai.RequestTimeout");

    // Keyed per HttpResponseMessage (not HttpRequestMessage) so Polly retries never read stale error codes.
    private static readonly ConditionalWeakTable<HttpResponseMessage, CachedCode> ResponseCodeCache = new();

    private sealed record CachedCode(string? Value);

    public static bool IsNonRetryableCode(string? code) =>
        code?.Trim().ToLowerInvariant() is "rate_limit" or "auth" or "not_configured";

    public static async Task<string?> TryExtractDetailCodeAsync(
        HttpResponseMessage response,
        CancellationToken ct = default)
    {
        if (ResponseCodeCache.TryGetValue(response, out var cached))
        {
            return cached.Value;
        }

        if (response.Content is null)
        {
            return null;
        }

        string? extracted = null;
        try
        {
            var body = await ReadBoundedStringAsync(response.Content, MaxErrorBodyBytes, ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("detail", out var detail) &&
                    detail.ValueKind == JsonValueKind.Object &&
                    detail.TryGetProperty("code", out var codeProp) &&
                    codeProp.ValueKind == JsonValueKind.String)
                {
                    var code = codeProp.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        extracted = code.Length <= MaxReasonLength ? code : code[..MaxReasonLength];
                    }
                }
            }
        }
        catch (JsonException)
        {
            extracted = null;
        }

        ResponseCodeCache.AddOrUpdate(response, new CachedCode(extracted));
        return extracted;
    }

    private static async Task<string> ReadBoundedStringAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken ct)
    {
        // Do not dispose the stream owned by HttpContent; callers may still dispose HttpResponseMessage.
        var stream = await content.ReadAsStreamAsync(ct);
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        var buffer = new byte[maxBytes];
        var totalRead = 0;

        while (totalRead < maxBytes)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, maxBytes - totalRead), ct);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }

        return totalRead == 0 ? string.Empty : Encoding.UTF8.GetString(buffer, 0, totalRead);
    }
}

