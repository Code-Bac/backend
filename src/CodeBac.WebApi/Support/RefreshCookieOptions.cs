namespace CodeBac.WebApi.Support;

/// <summary>
/// Canonical cookie configuration for the <c>refresh_token</c> cookie shared across
/// auth endpoints and account-deletion cleanup so browsers always match the exact path/flags.
/// </summary>
public static class RefreshCookieOptions
{
    public const string CookieName = "refresh_token";
    public const string CookiePath = "/api/v1/auth";

    public static CookieOptions Build(DateTimeOffset? expires = null) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.None,
        Path = CookiePath,
        IsEssential = true,
        Expires = expires
    };
}

