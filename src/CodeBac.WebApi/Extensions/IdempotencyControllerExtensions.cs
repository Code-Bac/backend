using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace CodeBac.WebApi.Extensions;

public static class IdempotencyControllerExtensions
{
    public static string? ExtractIdempotencyKey(this ControllerBase controller)
    {
        if (!controller.Request.Headers.TryGetValue(IIdempotencyService.HeaderName, out var values))
        {
            return null;
        }

        if (values.Count != 1)
        {
            throw new ValidationAppException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["idempotencyKey"] = ["Only one Idempotency-Key header may be supplied."]
                });
        }

        return values[0] ?? string.Empty;
    }

    public static async Task<ActionResult> ExecuteIdempotentAsync<T>(
        this ControllerBase controller,
        IIdempotencyService idempotency,
        string scope,
        object? requestPayload,
        int successStatusCode,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        var key = controller.ExtractIdempotencyKey();
        var result = await idempotency.ExecuteAsync(scope, key, requestPayload, successStatusCode, action, ct);
        return new ContentResult
        {
            StatusCode = result.StatusCode,
            Content = result.ResponseBodyJson,
            ContentType = "application/json; charset=utf-8"
        };
    }
}

