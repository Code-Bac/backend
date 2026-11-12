namespace CodeBac.Application.Common;

public class AppException : Exception
{
    public string ErrorCode { get; }
    public int StatusCode { get; }

    /// <summary>
    /// Optional machine-readable context returned alongside the RFC 7807 problem details
    /// (for example the resumable <c>attemptId</c> on a 409 ACTIVE_ATTEMPT_EXISTS).
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Details { get; }

    public AppException(
        string message,
        string errorCode = "APP_ERROR",
        int statusCode = 400,
        IReadOnlyDictionary<string, object?>? details = null)
        : base(message)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
        Details = details;
    }
}

public class NotFoundException : AppException
{
    public NotFoundException(string resource, object id)
        : base($"{resource} with id '{id}' was not found.", "NOT_FOUND", 404) { }
}

public class ForbiddenException : AppException
{
    public ForbiddenException(string message = "Access denied.")
        : base(message, "FORBIDDEN", 403) { }
}

public class ConflictException : AppException
{
    public ConflictException(
        string message,
        string errorCode = "CONFLICT",
        IReadOnlyDictionary<string, object?>? details = null)
        : base(message, errorCode, 409, details) { }
}

public class ServiceUnavailableException : AppException
{
    public ServiceUnavailableException(string message = "Service temporarily unavailable.", string errorCode = "SERVICE_UNAVAILABLE")
        : base(message, errorCode, 503) { }
}
