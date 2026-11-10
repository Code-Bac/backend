namespace CodeBac.Application.Common;

public class AppException : Exception
{
    public string ErrorCode { get; }
    public int StatusCode { get; }

    public AppException(string message, string errorCode = "APP_ERROR", int statusCode = 400)
        : base(message)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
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
    public ConflictException(string message, string errorCode = "CONFLICT")
        : base(message, errorCode, 409) { }
}

public class ServiceUnavailableException : AppException
{
    public ServiceUnavailableException(string message = "Service temporarily unavailable.", string errorCode = "SERVICE_UNAVAILABLE")
        : base(message, errorCode, 503) { }
}
