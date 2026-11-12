using CodeBac.Infrastructure.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Test-only fallbacks for configuration that must never be committed to appsettings.json
/// (JWT signing key) and for the database connection string used by integration tests.
/// </summary>
public static class TestConfiguration
{
    public const string JwtKey = "Integration_Test_Signing_Key_For_Jwt_Verification_Min_32_Bytes!";
    public const string JwtIssuer = "CodeBacApi";
    public const string JwtAudience = "CodeBacClient";

    /// <summary>
    /// Supplies a valid JWT configuration when the host did not receive one from
    /// user-secrets or environment variables (e.g. a filtered local test run).
    /// Real values always win.
    /// </summary>
    public static void ApplyJwtFallback(IServiceCollection services)
    {
        services.PostConfigure<JwtOptions>(options =>
        {
            if (string.IsNullOrWhiteSpace(options.Key))
            {
                options.Key = JwtKey;
            }

            if (string.IsNullOrWhiteSpace(options.Issuer))
            {
                options.Issuer = JwtIssuer;
            }

            if (string.IsNullOrWhiteSpace(options.Audience))
            {
                options.Audience = JwtAudience;
            }
        });
    }
}
