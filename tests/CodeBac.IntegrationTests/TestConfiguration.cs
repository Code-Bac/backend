using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Test-only fallbacks for configuration that must never be committed to appsettings.json
/// (JWT signing key) and for isolating integration tests from the demo database.
/// </summary>
public static class TestConfiguration
{
    public const string JwtKey = "Integration_Test_Signing_Key_For_Jwt_Verification_Min_32_Bytes!";
    public const string JwtIssuer = "CodeBacApi";
    public const string JwtAudience = "CodeBacClient";

    /// <summary>
    /// Validates that <paramref name="testConnection"/> is explicitly configured and does not
    /// point to the demo database (<paramref name="demoConnection"/>, <c>CODEBAC_DEMO_CONNECTION</c>,
    /// <c>DATABASE_URL</c>, <c>DATABASE_URL_UNPOOLED</c>, or file/secret-configured
    /// <c>ConnectionStrings:Neon</c> / <c>ConnectionStrings:DefaultConnection</c>).
    /// </summary>
    public static string EnsureIsolatedTestConnection(string? testConnection, string? demoConnection = null)
    {
        if (string.IsNullOrWhiteSpace(testConnection))
        {
            throw new InvalidOperationException(
                "CODEBAC_TEST_CONNECTION must be set to an isolated PostgreSQL database so integration tests never touch the demo database.");
        }

        var demoCandidates = !string.IsNullOrWhiteSpace(demoConnection)
            ? [demoConnection]
            : LoadConfiguredDemoConnections();

        var hasTestEndpoint = TryParseEndpoint(testConnection, out var testEndpoint);

        foreach (var candidate in demoCandidates)
        {
            if (string.Equals(testConnection.Trim(), candidate.Trim(), StringComparison.OrdinalIgnoreCase) ||
                (hasTestEndpoint &&
                 TryParseEndpoint(candidate, out var demoEndpoint) &&
                 EndpointsMatch(testEndpoint, demoEndpoint)))
            {
                throw new InvalidOperationException(
                    "CODEBAC_TEST_CONNECTION resolves to the demo database. Point CODEBAC_TEST_CONNECTION to an isolated local database or Neon test branch.");
            }
        }

        return testConnection;
    }

    /// <summary>
    /// Supplies <c>ConnectionStrings:DefaultConnection</c> from <c>CODEBAC_TEST_CONNECTION</c>
    /// before <c>Program.cs</c> validates startup configuration, refusing to run against the demo DB.
    /// </summary>
    public static void ApplyHostOverrides(IWebHostBuilder builder)
    {
        var isolated = EnsureIsolatedTestConnection(Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION"));
        builder.UseSetting("ConnectionStrings:DefaultConnection", isolated);
    }

    /// <summary>
    /// Rebinds <see cref="CodeBacDbContext"/> to the validated isolated <c>CODEBAC_TEST_CONNECTION</c>
    /// so integration test factories never fall through to <c>appsettings.Local.json</c>.
    /// </summary>
    public static void ApplyDatabaseOverride(IServiceCollection services)
    {
        var isolated = EnsureIsolatedTestConnection(Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION"));

        services.RemoveAll<DbContextOptions<CodeBacDbContext>>();
        services.RemoveAll<DbContextOptions>();
        services.AddDbContext<CodeBacDbContext>(options =>
            options.UseNpgsql(
                isolated,
                npgsql => npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName)));
    }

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

    private static IReadOnlyList<string> LoadConfiguredDemoConnections()
    {
        var candidates = new List<string>();

        foreach (var envVar in new[] { "CODEBAC_DEMO_CONNECTION", "DATABASE_URL", "DATABASE_URL_UNPOOLED" })
        {
            var value = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(value))
            {
                candidates.Add(value);
            }
        }

        var dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !File.Exists(Path.Combine(dir, "src", "CodeBac.WebApi", "appsettings.json")))
        {
            dir = Directory.GetParent(dir)?.FullName;
        }

        if (!string.IsNullOrEmpty(dir))
        {
            // Read file/user-secret connection strings without process environment variables so CI
            // setting ConnectionStrings__DefaultConnection == CODEBAC_TEST_CONNECTION does not
            // misclassify the isolated CI container as the demo database.
            var config = new ConfigurationBuilder()
                .SetBasePath(Path.Combine(dir, "src", "CodeBac.WebApi"))
                .AddJsonFile("appsettings.json", optional: true)
                .AddJsonFile("appsettings.Local.json", optional: true)
                .AddUserSecrets<CodeBac.WebApi.Controllers.HealthController>(optional: true)
                .Build();

            foreach (var key in new[] { "Neon", "DefaultConnection", config["DatabaseProvider"] })
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                var conn = config.GetConnectionString(key);
                if (!string.IsNullOrWhiteSpace(conn))
                {
                    candidates.Add(conn);
                }
            }
        }

        return candidates;
    }

    private static bool EndpointsMatch(PgEndpoint a, PgEndpoint b) =>
        a.Host == b.Host &&
        a.Port == b.Port &&
        (string.IsNullOrEmpty(a.Database) || string.IsNullOrEmpty(b.Database) || a.Database == b.Database);

    private static bool TryParseEndpoint(string connectionString, out PgEndpoint endpoint)
    {
        endpoint = default;
        var trimmed = connectionString.Trim();

        if (trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                var db = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
                var port = uri.Port > 0 ? uri.Port : 5432;
                endpoint = new PgEndpoint(NormalizeHost(uri.Host), port, db.ToLowerInvariant());
                return true;
            }

            // Fallback when unescaped special characters in userinfo prevent Uri.TryCreate.
            var schemeEnd = trimmed.IndexOf("://", StringComparison.Ordinal) + 3;
            var atIndex = trimmed.LastIndexOf('@');
            var hostStart = atIndex >= schemeEnd ? atIndex + 1 : schemeEnd;
            var queryStart = trimmed.IndexOf('?', hostStart);
            var authorityAndPath = queryStart >= 0 ? trimmed[hostStart..queryStart] : trimmed[hostStart..];
            var slashIndex = authorityAndPath.IndexOf('/');
            var hostPort = slashIndex >= 0 ? authorityAndPath[..slashIndex] : authorityAndPath;
            var dbPart = slashIndex >= 0 ? Uri.UnescapeDataString(authorityAndPath[(slashIndex + 1)..].Trim('/')) : string.Empty;

            var colonIndex = hostPort.LastIndexOf(':');
            var host = colonIndex > 0 ? hostPort[..colonIndex] : hostPort;
            var portParsed = colonIndex > 0 && int.TryParse(hostPort[(colonIndex + 1)..], out var p) && p > 0 ? p : 5432;

            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }

            endpoint = new PgEndpoint(NormalizeHost(host), portParsed, dbPart.ToLowerInvariant());
            return true;
        }

        try
        {
            var csb = new NpgsqlConnectionStringBuilder(trimmed);
            if (string.IsNullOrWhiteSpace(csb.Host))
            {
                return false;
            }

            endpoint = new PgEndpoint(
                NormalizeHost(csb.Host),
                csb.Port > 0 ? csb.Port : 5432,
                (csb.Database ?? string.Empty).Trim().ToLowerInvariant());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeHost(string host)
    {
        var normalized = host.Trim().ToLowerInvariant();
        if (normalized.EndsWith(".neon.tech", StringComparison.OrdinalIgnoreCase))
        {
            var firstDot = normalized.IndexOf('.');
            if (firstDot > 0)
            {
                var label = normalized[..firstDot];
                if (label.EndsWith("-pooler", StringComparison.OrdinalIgnoreCase))
                {
                    normalized = label[..^"-pooler".Length] + normalized[firstDot..];
                }
            }
        }

        return normalized;
    }

    private readonly record struct PgEndpoint(string Host, int Port, string Database);
}
