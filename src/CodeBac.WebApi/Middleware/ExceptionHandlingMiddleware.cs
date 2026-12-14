using System.Net;
using CodeBac.Application.Common;
using FluentValidation;

namespace CodeBac.WebApi.Middleware;

public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);

            // Normalize framework/routing status codes (e.g. unmatched 404 or 405) with empty bodies.
            if (!context.Response.HasStarted &&
                context.Response.StatusCode >= 400 &&
                string.IsNullOrEmpty(context.Response.ContentType))
            {
                var (code, detail) = MapFrameworkStatus(context.Response.StatusCode);
                await ProblemDetailsWriter.WriteAsync(context, context.Response.StatusCode, code, detail);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogDebug("Request aborted by client for {Path}", context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 499;
            }
        }
        catch (AppException ex)
        {
            _logger.LogWarning("Handled application exception: {ErrorCode} - {Message}", ex.ErrorCode, ex.Message);
            await ProblemDetailsWriter.WriteAsync(context, ex.StatusCode, ex.ErrorCode, ex.Message, ex.Errors, ex.Details);
        }
        catch (ValidationException ex)
        {
            var errors = ex.Errors
                .GroupBy(e => ProblemDetailsWriter.NormalizeFieldKey(e.PropertyName))
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(e => e.ErrorMessage).Distinct().ToArray(),
                    StringComparer.Ordinal);

            _logger.LogWarning("Handled validation exception for {Path}", context.Request.Path);
            await ProblemDetailsWriter.WriteAsync(
                context,
                StatusCodes.Status400BadRequest,
                ErrorCodes.ValidationError,
                "One or more validation errors occurred.",
                errors);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception for {Path}", context.Request.Path);
            await ProblemDetailsWriter.WriteAsync(
                context,
                (int)HttpStatusCode.InternalServerError,
                ErrorCodes.InternalServerError,
                "An unexpected error occurred.");
        }
    }

    private static (string Code, string Detail) MapFrameworkStatus(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => (ErrorCodes.ValidationError, "The request was invalid."),
        StatusCodes.Status401Unauthorized => (ErrorCodes.Unauthorized, "Authentication is required."),
        StatusCodes.Status403Forbidden => (ErrorCodes.Forbidden, "You do not have permission to perform this action."),
        StatusCodes.Status404NotFound => (ErrorCodes.ResourceNotFound, "The requested resource was not found."),
        StatusCodes.Status405MethodNotAllowed => (ErrorCodes.MethodNotAllowed, "The HTTP method is not allowed for this endpoint."),
        StatusCodes.Status409Conflict => (ErrorCodes.Conflict, "The request conflicts with the current state."),
        StatusCodes.Status422UnprocessableEntity => (ErrorCodes.UnprocessableEntity, "The request could not be processed."),
        StatusCodes.Status429TooManyRequests => (ErrorCodes.RateLimitExceeded, "Too many requests. Please try again later."),
        _ => (ErrorCodes.AppError, "Request failed.")
    };
}
