using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodeBac.WebApi.Extensions;

/// <summary>
/// Enriches every OpenAPI operation with the RFC 7807 <c>application/problem+json</c> error
/// responses actually emitted by the middleware and controllers (§15.4 / G4).
/// </summary>
public sealed class ProblemDetailsOperationFilter : IOperationFilter
{
    private static readonly HashSet<string> NoConflictMutatingPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "api/v1/auth/logout",
        "api/v1/auth/forgot-password",
        "api/v1/auth/resend-verification",
        "api/v1/auth/resend-confirmation",
        "api/v1/auth/login",
        "api/v1/auth/refresh",
        "api/v1/code/run",
        "api/v1/ai/tutor"
    };

    private static readonly HashSet<string> AdditionalForbiddenPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "api/v1/auth/login",
        "api/v1/auth/refresh",
        "api/v1/users/me",
        "api/v1/users/profile"
    };

    private static readonly HashSet<string> AdditionalNotFoundPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "api/v1/auth/verify-email",
        "api/v1/auth/confirm-email",
        "api/v1/ai/tutor",
        "api/v1/admin/ai/generate-questions",
        "api/v1/admin/ai/generate-summary",
        "api/v1/community/posts"
    };

    private static readonly HashSet<string> GetConflictPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "api/v1/quizzes/{id}/attempts/{attemptId}",
        "api/v1/mock-exams/{id}/attempts/{attemptId}"
    };

    private static readonly HashSet<string> ExternalServicePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "api/v1/code/run",
        "api/v1/exercises/{id}/submit",
        "api/v1/exercises/{id}/hints",
        "api/v1/ai/tutor",
        "api/v1/admin/ai/generate-questions",
        "api/v1/admin/ai/generate-summary"
    };

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var relativePath = (context.ApiDescription.RelativePath ?? string.Empty).Trim('/');
        if (relativePath.Equals("health", StringComparison.OrdinalIgnoreCase) ||
            relativePath.Equals("api/v1/health", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var method = context.ApiDescription.HttpMethod?.ToUpperInvariant() ?? "GET";
        var methodInfo = context.MethodInfo;
        var controllerType = methodInfo.DeclaringType;

        var allowAnonymous = methodInfo.GetCustomAttributes(true).OfType<AllowAnonymousAttribute>().Any();
        var authorizeAttrs = methodInfo.GetCustomAttributes(true).OfType<AuthorizeAttribute>()
            .Concat(controllerType?.GetCustomAttributes(true).OfType<AuthorizeAttribute>() ?? [])
            .ToList();
        var requiresAuth = !allowAnonymous && authorizeAttrs.Count > 0;
        var requiresRole = requiresAuth && authorizeAttrs.Any(a => !string.IsNullOrWhiteSpace(a.Roles));

        var hasRateLimit = methodInfo.GetCustomAttributes(true).OfType<EnableRateLimitingAttribute>().Any()
            || (controllerType?.GetCustomAttributes(true).OfType<EnableRateLimitingAttribute>().Any() ?? false)
            || methodInfo.GetCustomAttributes(true).OfType<ServiceFilterAttribute>()
                .Any(a => a.ServiceType == typeof(ParentLinkingRateLimitFilter));

        var problemSchema = context.SchemaGenerator.GenerateSchema(typeof(ProblemDetails), context.SchemaRepository);

        operation.Responses ??= new OpenApiResponses();

        // 400 Bad Request (validation / query / malformed payload errors)
        AddProblemResponse(operation, "400", "Bad Request", problemSchema);

        // 401 Unauthorized
        if (requiresAuth
            || relativePath.Equals("api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
            || relativePath.Equals("api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase))
        {
            AddProblemResponse(operation, "401", "Unauthorized", problemSchema);
        }

        // 403 Forbidden (role checks, locked exercise solutions, suspended/unverified accounts)
        if (requiresRole
            || AdditionalForbiddenPaths.Contains(relativePath)
            || relativePath.StartsWith("api/v1/exercises/", StringComparison.OrdinalIgnoreCase))
        {
            AddProblemResponse(operation, "403", "Forbidden", problemSchema);
        }

        // 404 Not Found (route-parameter lookups and body-referenced entity lookups)
        if (relativePath.Contains('{', StringComparison.Ordinal)
            || relativePath.StartsWith("api/v1/users/", StringComparison.OrdinalIgnoreCase)
            || relativePath.StartsWith("api/v1/progress/", StringComparison.OrdinalIgnoreCase)
            || relativePath.StartsWith("api/v1/gamification/", StringComparison.OrdinalIgnoreCase)
            || relativePath.StartsWith("api/v1/parent/", StringComparison.OrdinalIgnoreCase)
            || AdditionalNotFoundPaths.Contains(relativePath))
        {
            AddProblemResponse(operation, "404", "Not Found", problemSchema);
        }

        // 409 Conflict (state / quota / uniqueness / idempotency conflicts, plus expired/submitted attempt GETs)
        if ((method is "POST" or "PUT" or "PATCH" or "DELETE" && !NoConflictMutatingPaths.Contains(relativePath))
            || (method == "GET" && GetConflictPaths.Contains(relativePath)))
        {
            AddProblemResponse(operation, "409", "Conflict", problemSchema);
        }

        // 429 Too Many Requests (rate-limited endpoints + login lockout)
        if (hasRateLimit || relativePath.Equals("api/v1/auth/login", StringComparison.OrdinalIgnoreCase))
        {
            AddProblemResponse(operation, "429", "Too Many Requests", problemSchema);
        }

        // 503 Service Unavailable (downstream runner / AI dependencies)
        if (ExternalServicePaths.Contains(relativePath))
        {
            AddProblemResponse(operation, "503", "Service Unavailable", problemSchema);
        }
    }

    private static void AddProblemResponse(
        OpenApiOperation operation,
        string statusCode,
        string description,
        IOpenApiSchema problemSchema)
    {
        if (operation.Responses!.ContainsKey(statusCode))
        {
            return;
        }

        operation.Responses[statusCode] = new OpenApiResponse
        {
            Description = description,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/problem+json"] = new OpenApiMediaType
                {
                    Schema = problemSchema
                }
            }
        };
    }
}

