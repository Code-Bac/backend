using System.Diagnostics;
using CodeBac.Application.Common;
using Microsoft.AspNetCore.Http;

namespace CodeBac.Infrastructure.Http;

/// <summary>
/// Propagates the current request's <c>X-Correlation-Id</c> header to outbound service calls
/// (code runner and AI service).
/// </summary>
public sealed class CorrelationIdDelegatingHandler : DelegatingHandler
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CorrelationIdDelegatingHandler(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var correlationId = ResolveCorrelationId();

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
}

