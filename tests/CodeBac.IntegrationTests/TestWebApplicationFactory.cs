using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodeBac.IntegrationTests;

public class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "TestScheme";

    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var userIdStr = Request.Headers["X-Test-User-Id"].FirstOrDefault();
        var userId = Guid.TryParse(userIdStr, out var g) ? g : Guid.NewGuid();
        var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "student";
        var email = Request.Headers["X-Test-Email"].FirstOrDefault() ?? $"test_{userId:N}@codebac.org";

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Email, email),
            new Claim(ClaimTypes.Role, role)
        };

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

public class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    protected virtual bool ReindexQueueEnabled => true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        TestConfiguration.ApplyHostOverrides(builder);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            // Existing governance tests assert re-index marker writing; production defaults
            // to disabled via appsettings.json (Content:ReindexQueueEnabled = false).
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Content:ReindexQueueEnabled"] = ReindexQueueEnabled ? "true" : "false"
            });
        });

        // Integration tests write real rows, so they must never touch the demo database
        // by accident. appsettings.Local.json selects DatabaseProvider=Neon and is appended
        // after environment config, so an env var alone loses the precedence battle; rebind
        // the context options instead. Point CODEBAC_TEST_CONNECTION at an isolated database
        // (local codebac_test or a Neon branch) that already has the migrations applied.
        builder.ConfigureTestServices(services =>
        {
            TestConfiguration.ApplyDatabaseOverride(services);
            TestConfiguration.ApplyJwtFallback(services);

            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                options.DefaultScheme = TestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                options.DefaultScheme = TestAuthHandler.SchemeName;
            });
        });
    }

    public HttpClient CreateAuthenticatedClient(Guid? userId = null, string role = "student")
    {
        var client = CreateClient();
        var id = userId ?? Guid.NewGuid();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", id.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }
}

/// <summary>
/// Test host variant with the production default (<c>Content:ReindexQueueEnabled=false</c>)
/// so approval flows can assert that no re-index marker rows are written.
/// </summary>
public sealed class DisabledReindexTestWebApplicationFactory : TestWebApplicationFactory
{
    protected override bool ReindexQueueEnabled => false;
}
