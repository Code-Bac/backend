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

        return app;
    }
}
