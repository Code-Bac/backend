namespace CodeBac.Application.Common;

public class AppException : Exception
{
    public string ErrorCode { get; }
    public int StatusCode { get; }

    /// <summary>
    /// Optional field-level validation errors populated in the RFC 7807 <c>errors</c> envelope.
    /// </summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; }

    /// <summary>
    /// Optional machine-readable context returned alongside the RFC 7807 problem details
    /// (for example the resumable <c>attemptId</c> on a 409 ACTIVE_ATTEMPT_EXISTS).
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Details { get; }

    public AppException(
        string message,
        string errorCode = ErrorCodes.AppError,
        int statusCode = 400,
        IReadOnlyDictionary<string, object?>? details = null,
        IReadOnlyDictionary<string, string[]>? errors = null)
        : base(message)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
        Details = details;
        Errors = errors;
    }
}

public class NotFoundException : AppException
{
    public NotFoundException(string resource, object id)
        : base($"{resource} with id '{id}' was not found.", ErrorCodes.ResourceNotFound, 404) { }
}

public class ForbiddenException : AppException
{
    public ForbiddenException(string message = "Access denied.", string errorCode = ErrorCodes.Forbidden)
        : base(message, errorCode, 403) { }
}

public class ConflictException : AppException
{
    public ConflictException(
        string message,
        string errorCode = ErrorCodes.Conflict,
        IReadOnlyDictionary<string, object?>? details = null)
        : base(message, errorCode, 409, details) { }
}

public class ValidationAppException : AppException
{
    public ValidationAppException(
        string message = "One or more validation errors occurred.",
        IReadOnlyDictionary<string, string[]>? errors = null,
        string errorCode = ErrorCodes.ValidationError)
        : base(message, errorCode, 400, errors: errors) { }
}

public class UnprocessableEntityException : AppException
{
    public UnprocessableEntityException(
        string message = "The request was well-formed but could not be processed.",
        string errorCode = ErrorCodes.UnprocessableEntity,
        IReadOnlyDictionary<string, string[]>? errors = null)
        : base(message, errorCode, 422, errors: errors) { }
}

public class ServiceUnavailableException : AppException
{
    public ServiceUnavailableException(
        string message = "Service temporarily unavailable.",
        string errorCode = ErrorCodes.ServiceUnavailable,
        IReadOnlyDictionary<string, object?>? details = null)
        : base(message, errorCode, 503, details) { }
}
