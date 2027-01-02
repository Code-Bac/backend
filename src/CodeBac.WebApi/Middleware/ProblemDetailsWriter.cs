using System.Text.Json;
using System.Text.Json.Serialization;
using CodeBac.Application.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CodeBac.WebApi.Middleware;

/// <summary>
/// Centralizes construction and serialization of the §15.4 RFC 7807 Problem Details envelope
/// across exception middleware, model-validation responses, auth challenges, and rate limiting.
/// </summary>
internal static class ProblemDetailsWriter
{
    private const string CorrelationHeader = "X-Correlation-Id";
    private const string ProblemContentType = "application/problem+json";
    private const int MaxCorrelationIdLength = 64;
    private static readonly IReadOnlyDictionary<string, string[]> EmptyErrors = new Dictionary<string, string[]>();

    public static string SanitizeCorrelationId(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return Guid.NewGuid().ToString();
        }

        var trimmed = rawValue.Trim();
        if (trimmed.Length > MaxCorrelationIdLength)
        {
            return Guid.NewGuid().ToString();
        }

        foreach (var ch in trimmed)
        {
            // Strict token allowlist prevents CRLF injection and console log-structure spoofing.
            var allowed = (ch >= 'a' && ch <= 'z') ||
                          (ch >= 'A' && ch <= 'Z') ||
                          (ch >= '0' && ch <= '9') ||
                          ch is '.' or '_' or '-';
            if (!allowed)
            {
                return Guid.NewGuid().ToString();
            }
        }

        return trimmed;
    }

    public static string EnsureCorrelationId(HttpContext context)
    {
        string correlationId;

        if (context.Items.TryGetValue(CorrelationHeader, out var item) &&
            item is string itemStr && !string.IsNullOrWhiteSpace(itemStr))
        {
            correlationId = SanitizeCorrelationId(itemStr);
        }
        else if (context.Request.Headers.TryGetValue(CorrelationHeader, out var reqHeader) &&
                 !string.IsNullOrWhiteSpace(reqHeader.FirstOrDefault()))
        {
            correlationId = SanitizeCorrelationId(reqHeader.FirstOrDefault());
        }
        else if (context.Response.Headers.TryGetValue(CorrelationHeader, out var respHeader) &&
                 !string.IsNullOrWhiteSpace(respHeader.FirstOrDefault()))
        {
            correlationId = SanitizeCorrelationId(respHeader.FirstOrDefault());
        }
        else
        {
            correlationId = Guid.NewGuid().ToString();
        }

        context.Items[CorrelationHeader] = correlationId;
        context.Response.Headers[CorrelationHeader] = correlationId;
        return correlationId;
    }

    public static Dictionary<string, object?> BuildEnvelope(
        HttpContext context,
        int statusCode,
        string code,
        string detail,
        IReadOnlyDictionary<string, string[]>? errors = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        var correlationId = EnsureCorrelationId(context);
        var slug = code.ToLowerInvariant().Replace('_', '-');

        var envelope = new Dictionary<string, object?>
        {
            ["type"] = $"https://codebac.org/errors/{slug}",
            ["title"] = code,
            ["status"] = statusCode,
            ["code"] = code,
            ["detail"] = detail,
            ["errors"] = errors ?? EmptyErrors,
            ["correlationId"] = correlationId,
            ["instance"] = context.Request.Path.ToString()
        };

        if (extensions is not null)
        {
            foreach (var (key, value) in extensions)
            {
                envelope.TryAdd(key, value);
            }
        }

        return envelope;
    }

    public static async Task WriteAsync(
        HttpContext context,
        int statusCode,
        string code,
        string detail,
        IReadOnlyDictionary<string, string[]>? errors = null,
        IReadOnlyDictionary<string, object?>? extensions = null,
        CancellationToken ct = default)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        var envelope = BuildEnvelope(context, statusCode, code, detail, errors, extensions);
        context.Response.ContentType = ProblemContentType;
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsync(JsonSerializer.Serialize(envelope, CodeBacJsonOptions.Default), ct);
    }

    public static IActionResult CreateValidationErrorResult(ActionContext actionContext)
    {
        var errors = NormalizeModelStateErrors(actionContext.ModelState);
        var envelope = BuildEnvelope(
            actionContext.HttpContext,
            StatusCodes.Status400BadRequest,
            ErrorCodes.ValidationError,
            "One or more validation errors occurred.",
            errors);

        return new ObjectResult(envelope)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { ProblemContentType }
        };
    }

    public static IReadOnlyDictionary<string, string[]> NormalizeModelStateErrors(ModelStateDictionary modelState)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawKey, entry) in modelState)
        {
            if (entry.Errors.Count == 0)
            {
                continue;
            }

            var field = NormalizeFieldKey(rawKey);
            if (!grouped.TryGetValue(field, out var messages))
            {
                messages = [];
                grouped[field] = messages;
            }

            foreach (var err in entry.Errors)
            {
                var msg = SanitizeModelErrorMessage(err);
                if (!messages.Contains(msg))
                {
                    messages.Add(msg);
                }
            }
        }

        return grouped.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray(), StringComparer.Ordinal);
    }

    public static string NormalizeFieldKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return "request";
        }

        var key = rawKey.Trim();
        if (key.StartsWith("$.", StringComparison.Ordinal))
        {
            key = key[2..];
        }
        else if (key == "$")
        {
            return "request";
        }

        var segments = key.Split('.', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i] = ToCamelCaseSegment(segments[i]);
        }

        return segments.Length == 0 ? "request" : string.Join('.', segments);
    }

    private static string SanitizeModelErrorMessage(ModelError err)
    {
        if (err.Exception is JsonException ||
            (!string.IsNullOrWhiteSpace(err.ErrorMessage) &&
             (err.ErrorMessage.Contains("JSON value could not be converted", StringComparison.OrdinalIgnoreCase) ||
              err.ErrorMessage.Contains("CodeBac.", StringComparison.Ordinal))))
        {
            return "The supplied value has an invalid format or type.";
        }

        return !string.IsNullOrWhiteSpace(err.ErrorMessage)
            ? err.ErrorMessage
            : "The supplied value is invalid.";
    }

    private static string ToCamelCaseSegment(string segment)
    {
        if (string.IsNullOrEmpty(segment) || char.IsLower(segment[0]))
        {
            return segment;
        }

        return char.ToLowerInvariant(segment[0]) + segment[1..];
    }
}

