using CodeBac.Application.Common;
using Serilog.Context;

namespace CodeBac.WebApi.Middleware;

public class CorrelationIdMiddleware
{
    private const string HeaderName = CorrelationContext.HeaderName;
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ProblemDetailsWriter.EnsureCorrelationId(context);
        context.TraceIdentifier = correlationId;

        context.Response.OnStarting(() =>
        {
            if (!context.Response.Headers.ContainsKey(HeaderName))
            {
                context.Response.Headers[HeaderName] = correlationId;
            }
            return Task.CompletedTask;
        });

        var previous = CorrelationContext.Current;
        CorrelationContext.Current = correlationId;
        using var serilogScope = LogContext.PushProperty("CorrelationId", correlationId);
        try
        {
            await _next(context);
        }
        finally
        {
            CorrelationContext.Current = previous;
        }
    }
}
