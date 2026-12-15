using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using CodeBac.Application.Common;
using CodeBac.Application.Options;
using CodeBac.WebApi.Middleware;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace CodeBac.WebApi.Support;

/// <summary>
/// Enforces per-parent-account AND per-IP rate limiting on parent linking attempts
/// (default: 5 attempts per 15 minutes) using a chained <see cref="PartitionedRateLimiter{TResource}"/>.
/// </summary>
public sealed class ParentLinkingRateLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<HttpContext> _limiter;
    private readonly int _defaultRetryAfterSeconds;

    public ParentLinkingRateLimiter(IOptions<ParentLinkingOptions> options)
    {
        var cfg = options.Value;
        var permitLimit = cfg.PermitLimit;
        var window = TimeSpan.FromMinutes(cfg.WindowMinutes);
        _defaultRetryAfterSeconds = Math.Max(1, (int)window.TotalSeconds);

        var accountLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var userId = context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId))
            {
                return RateLimitPartition.GetNoLimiter("anonymous");
            }

            return RateLimitPartition.GetFixedWindowLimiter($"parent:{userId}", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        var ipLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter($"ip:{ip}", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        _limiter = PartitionedRateLimiter.CreateChained(accountLimiter, ipLimiter);
    }

    public ValueTask<RateLimitLease> AcquireAsync(HttpContext context, CancellationToken ct) =>
        _limiter.AcquireAsync(context, 1, ct);

    public int GetRetryAfterSeconds(RateLimitLease lease) =>
        lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : _defaultRetryAfterSeconds;

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Action filter rejecting excessive parent-linking requests with <c>429 Too Many Requests</c>,
/// a standard <c>Retry-After</c> header, and the canonical RFC 7807 Problem Details body.
/// </summary>
public sealed class ParentLinkingRateLimitFilter : IAsyncActionFilter
{
    private readonly ParentLinkingRateLimiter _rateLimiter;

    public ParentLinkingRateLimitFilter(ParentLinkingRateLimiter rateLimiter)
    {
        _rateLimiter = rateLimiter;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        using var lease = await _rateLimiter.AcquireAsync(context.HttpContext, context.HttpContext.RequestAborted);
        if (!lease.IsAcquired)
        {
            var retryAfterSeconds = _rateLimiter.GetRetryAfterSeconds(lease);
            context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

            await ProblemDetailsWriter.WriteAsync(
                context.HttpContext,
                StatusCodes.Status429TooManyRequests,
                ErrorCodes.RateLimitExceeded,
                "Too many parent linking attempts. Please wait and try again.",
                extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds },
                ct: context.HttpContext.RequestAborted);
            return;
        }

        await next();
    }
}

