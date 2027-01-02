using System.Diagnostics;
using CodeBac.Application.Common;
using Microsoft.AspNetCore.Http;

namespace CodeBac.Infrastructure.Http;

/// <summary>
/// Propagates the current request's <c>X-Correlation-Id</c> header to outbound service calls
/// (code runner and AI service) after strict ASCII token validation.
/// </summary>
public sealed class CorrelationIdDelegatingHandler : DelegatingHandler
{
    private const int MaxCorrelationIdLength = 64;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CorrelationIdDelegatingHandler(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var correlationId = Sanitize(ResolveCorrelationId());

        request.Headers.Remove(CorrelationContext.HeaderName);
        request.Headers.TryAddWithoutValidation(CorrelationContext.HeaderName, correlationId);

        return base.SendAsync(request, cancellationToken);
    }

    private string ResolveCorrelationId()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext is not null &&
            httpContext.Items.TryGetValue(CorrelationContext.HeaderName, out var item) &&
            item is string itemId &&
            !string.IsNullOrWhiteSpace(itemId))
        {
            return itemId;
        }

        if (!string.IsNullOrWhiteSpace(CorrelationContext.Current))
        {
            return CorrelationContext.Current;
        }

        if (!string.IsNullOrWhiteSpace(httpContext?.TraceIdentifier))
        {
            return httpContext.TraceIdentifier;
        }

        return Activity.Current?.Id ?? Guid.NewGuid().ToString();
    }

    private static string Sanitize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Guid.NewGuid().ToString();
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > MaxCorrelationIdLength)
        {
            return Guid.NewGuid().ToString();
        }

        foreach (var ch in trimmed)
        {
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
}
