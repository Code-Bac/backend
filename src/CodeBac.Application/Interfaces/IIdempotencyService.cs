namespace CodeBac.Application.Interfaces;

public sealed record IdempotencyExecutionResult(
    int StatusCode,
    string ResponseBodyJson,
    bool WasReplayed);

public interface IIdempotencyService
{
    public const string HeaderName = "Idempotency-Key";

    Task<IdempotencyExecutionResult> ExecuteAsync<T>(
        string scope,
        string? idempotencyKey,
        object? requestPayload,
        int successStatusCode,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default);

    Task<int> CleanupExpiredAsync(CancellationToken ct = default);
}

