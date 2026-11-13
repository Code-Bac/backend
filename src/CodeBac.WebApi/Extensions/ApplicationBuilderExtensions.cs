using CodeBac.WebApi.Middleware;

namespace CodeBac.WebApi.Extensions;

public static class ApplicationBuilderExtensions
{
    public static WebApplication UseCodeBacMiddleware(this WebApplication app)
    {
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseHttpsRedirection();
        app.UseAuthentication();
        app.UseAuthorization();
        // Must run after authentication so user-keyed policies can partition correctly.
        app.UseRateLimiter();

        return app;
    }
}
