using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.Http;

/// <summary>
/// Dynamically attaches <c>X-Internal-Key</c> per outbound request from <see cref="IOptionsMonitor{TOptions}"/>
/// so secret rotations take effect without restarting or creating config drift.
/// </summary>
public sealed class InternalKeyDelegatingHandler<TOptions> : DelegatingHandler
    where TOptions : class
{
    private const string HeaderName = "X-Internal-Key";
    private readonly IOptionsMonitor<TOptions> _options;
    private readonly Func<TOptions, string?> _keySelector;

    public InternalKeyDelegatingHandler(
        IOptionsMonitor<TOptions> options,
        Func<TOptions, string?> keySelector)
    {
        _options = options;
        _keySelector = keySelector;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        request.Headers.Remove(HeaderName);
        var key = _keySelector(_options.CurrentValue);
        if (!string.IsNullOrWhiteSpace(key))
        {
            request.Headers.TryAddWithoutValidation(HeaderName, key.Trim());
        }

        return base.SendAsync(request, cancellationToken);
    }
}

