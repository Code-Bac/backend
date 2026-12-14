namespace CodeBac.Application.Common;

/// <summary>
/// Canonical machine-readable error codes returned in the RFC 7807 <c>code</c> field (§15.4).
/// </summary>
public static class ErrorCodes
{
    public const string AppError = "APP_ERROR";
    public const string ValidationError = "VALIDATION_ERROR";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string InvalidLinkingCode = "INVALID_LINK_CODE";
    public const string InvalidCredentials = "INVALID_CREDENTIALS";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string EmailNotVerified = "EMAIL_NOT_VERIFIED";
    public const string AccountSuspended = "ACCOUNT_SUSPENDED";
    public const string AccountLocked = "ACCOUNT_LOCKED";
    public const string Forbidden = "FORBIDDEN";
    public const string SolutionLocked = "SOLUTION_LOCKED";
    public const string ResourceNotFound = "RESOURCE_NOT_FOUND";
    public const string NotFound = "NOT_FOUND";
    public const string MethodNotAllowed = "METHOD_NOT_ALLOWED";
    public const string Conflict = "CONFLICT";
    public const string IdempotencyKeyReused = "IDEMPOTENCY_KEY_REUSED";
    public const string EmailAlreadyRegistered = "EMAIL_ALREADY_REGISTERED";
    public const string SubmissionLimitReached = "SUBMISSION_LIMIT_REACHED";
    public const string SubmissionLeaseExpired = "SUBMISSION_LEASE_EXPIRED";
    public const string HintLimitReached = "HINT_LIMIT_REACHED";
    public const string AttemptLimitReached = "ATTEMPT_LIMIT_REACHED";
    public const string AttemptExpired = "ATTEMPT_EXPIRED";
    public const string AttemptAlreadySubmitted = "ATTEMPT_ALREADY_SUBMITTED";
    public const string ActiveAttemptExists = "ACTIVE_ATTEMPT_EXISTS";
    public const string QuizBankEmpty = "QUIZ_BANK_EMPTY";
    public const string ExamBankEmpty = "EXAM_BANK_EMPTY";
    public const string DuplicateAnswer = "DUPLICATE_ANSWER";
    public const string QuestionNotInAttempt = "QUESTION_NOT_IN_ATTEMPT";
    public const string InvalidOption = "INVALID_OPTION";
    public const string RevisionNotPending = "REVISION_NOT_PENDING";
    public const string InvalidSnapshot = "INVALID_SNAPSHOT";
    public const string UnsupportedEntityType = "UNSUPPORTED_ENTITY_TYPE";
    public const string CommentsRequired = "COMMENTS_REQUIRED";
    public const string ExercisesRequired = "EXERCISES_REQUIRED";
    public const string SelfSuspension = "SELF_SUSPENSION";
    public const string InvalidCode = "INVALID_CODE";
    public const string UnsupportedLanguage = "UNSUPPORTED_LANGUAGE";
    public const string InvalidQuery = "INVALID_QUERY";
    public const string InvalidCount = "INVALID_COUNT";
    public const string UnprocessableEntity = "UNPROCESSABLE_ENTITY";
    public const string RateLimitExceeded = "RATE_LIMIT_EXCEEDED";
    public const string RunnerUnavailable = "RUNNER_UNAVAILABLE";
    public const string RunnerTimeout = "RUNNER_TIMEOUT";
    public const string AiUnavailable = "AI_UNAVAILABLE";
    public const string AiFeedbackUnavailable = "AI_FEEDBACK_UNAVAILABLE";
    public const string ServiceUnavailable = "SERVICE_UNAVAILABLE";
    public const string InternalServerError = "INTERNAL_SERVER_ERROR";
}

