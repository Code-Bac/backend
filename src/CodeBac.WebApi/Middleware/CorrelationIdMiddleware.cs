namespace CodeBac.WebApi.Middleware;

public class CorrelationIdMiddleware
{
    private const string HeaderName = "X-Correlation-Id";
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var raw = context.Request.Headers.TryGetValue(HeaderName, out var headerValue)
            ? headerValue.FirstOrDefault()
            : null;
        var correlationId = ProblemDetailsWriter.SanitizeCorrelationId(raw);

        context.Items[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        await _next(context);
    }
}
