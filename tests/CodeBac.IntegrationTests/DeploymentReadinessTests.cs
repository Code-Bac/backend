using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CodeBac.IntegrationTests;

public class DeploymentReadinessTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public DeploymentReadinessTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AutoMigrate_AppliesAllMigrationsOnEmptyDatabase()
    {
        await using var baseScope = _factory.Services.CreateAsyncScope();
        var baseDb = baseScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var expectedMigrations = baseDb.Database.GetMigrations().ToList();
        var baseConnString = baseDb.Database.GetConnectionString()!;

        var tempDbName = $"codebac_automig_{Guid.NewGuid():N}"[..40];
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnString)
        {
            Database = "postgres",
            Pooling = false
        };
        var tempBuilder = new NpgsqlConnectionStringBuilder(baseConnString)
        {
            Database = tempDbName,
            Pooling = false
        };

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{tempDbName}\";", adminConn);
            await createCmd.ExecuteNonQueryAsync();
        }

        try
        {
            await using var autoMigrateFactory = new AutoMigrateWebApplicationFactory(tempBuilder.ConnectionString);
            using var client = autoMigrateFactory.CreateClient();

            var healthResp = await client.GetAsync("/health");
            healthResp.StatusCode.Should().Be(HttpStatusCode.OK);

            // Swagger must remain disabled in Production.
            var swaggerResp = await client.GetAsync("/swagger/v1/swagger.json");
            swaggerResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

            await using var verifyScope = autoMigrateFactory.Services.CreateAsyncScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
            applied.Should().Equal(expectedMigrations,
                "Database:AutoMigrate=true must apply every EF Core migration on deploy");

            var roleManager = verifyScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            foreach (var role in new[] { "student", "parent", "admin", "reviewer" })
            {
                (await roleManager.RoleExistsAsync(role)).Should().BeTrue(
                    $"role '{role}' must be seeded after auto-migration");
            }
        }
        finally
        {
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using var dropCmd = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{tempDbName}\" WITH (FORCE);", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Cors_AllowsConfiguredVercelOrigin_WithCredentials()
    {
        using var client = _factory.CreateClient();

        using var allowedReq = new HttpRequestMessage(HttpMethod.Options, "/api/v1/subjects");
        allowedReq.Headers.Add("Origin", "https://codebac.vercel.app");
        allowedReq.Headers.Add("Access-Control-Request-Method", "GET");
        allowedReq.Headers.Add("Access-Control-Request-Headers", "authorization");

        var allowedResp = await client.SendAsync(allowedReq);
        ((int)allowedResp.StatusCode).Should().BeOneOf(200, 204);
        allowedResp.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedOrigins)
            .Should().BeTrue("CORS preflight must allow the configured Vercel frontend origin");
        allowedOrigins!.Should().ContainSingle().Which.Should().Be("https://codebac.vercel.app");
        allowedResp.Headers.TryGetValues("Access-Control-Allow-Credentials", out var allowCreds)
            .Should().BeTrue();
        allowCreds!.Should().ContainSingle().Which.Should().Be("true");

        using var blockedReq = new HttpRequestMessage(HttpMethod.Options, "/api/v1/subjects");
        blockedReq.Headers.Add("Origin", "https://evil.example");
        blockedReq.Headers.Add("Access-Control-Request-Method", "GET");

        var blockedResp = await client.SendAsync(blockedReq);
        blockedResp.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse(
            "unconfigured origins must not receive Access-Control-Allow-Origin");
    }

    [Fact]
    public async Task RenderBlueprint_ConfiguresFrankfurtHealthChecksAutoMigrateAndNoCommittedSecrets()
    {
        var repoRoot = FindRepoRoot();
        var renderYaml = await File.ReadAllTextAsync(Path.Combine(repoRoot, "render.yaml"));
        var apiDockerfile = await File.ReadAllTextAsync(Path.Combine(repoRoot, "Dockerfile"));
        var runnerDockerfile = await File.ReadAllTextAsync(Path.Combine(repoRoot, "runner", "Dockerfile"));
        var appSettingsRaw = await File.ReadAllTextAsync(Path.Combine(repoRoot, "src", "CodeBac.WebApi", "appsettings.json"));
        var deploymentDoc = await File.ReadAllTextAsync(Path.Combine(repoRoot, "DEPLOYMENT.md"));

        renderYaml.Should().Contain("name: codebac-api");
        renderYaml.Should().Contain("name: codebac-runner");

        var runnerIdx = renderYaml.IndexOf("name: codebac-runner", StringComparison.Ordinal);
        runnerIdx.Should().BeGreaterThan(0);
        var apiBlock = renderYaml[..runnerIdx];
        var runnerBlock = renderYaml[runnerIdx..];

        apiBlock.Should().Contain("region: frankfurt");
        apiBlock.Should().Contain("healthCheckPath: /health");
        apiBlock.Should().MatchRegex(@"key:\s*Database__AutoMigrate\s*\r?\n\s*value:\s*""true""");
        apiBlock.Should().MatchRegex(@"key:\s*Seed__Curriculum\s*\r?\n\s*value:\s*""true""");
        apiBlock.Should().Contain("https://codebac.vercel.app");

        runnerBlock.Should().Contain("region: frankfurt");
        runnerBlock.Should().Contain("healthCheckPath: /health");
        runnerBlock.Should().MatchRegex(@"key:\s*SANDBOX_STRICT\s*\r?\n\s*value:\s*""1""");

        foreach (var secretKey in new[]
        {
            "ConnectionStrings__DefaultConnection",
            "Jwt__Key",
            "Runner__BaseUrl",
            "Runner__InternalKey",
            "AiService__BaseUrl",
            "AiService__InternalKey",
            "RUNNER_INTERNAL_KEY"
        })
        {
            renderYaml.Should().MatchRegex(
                $@"key:\s*{secretKey}\s*\r?\n\s*sync:\s*false",
                $"render.yaml must declare {secretKey} with sync: false and no committed value");
        }

        apiDockerfile.Should().Contain("HEALTHCHECK").And.Contain("/health");
        runnerDockerfile.Should().Contain("HEALTHCHECK").And.Contain("/health").And.Contain("SANDBOX_STRICT=1");

        using (var doc = JsonDocument.Parse(appSettingsRaw))
        {
            var root = doc.RootElement;
            root.GetProperty("ConnectionStrings").GetProperty("DefaultConnection").GetString()
                .Should().BeEmpty("real DB credentials must never be committed to appsettings.json");
            root.GetProperty("Jwt").GetProperty("Key").GetString()
                .Should().BeEmpty("real JWT signing keys must never be committed to appsettings.json");
            root.GetProperty("AiService").GetProperty("BaseUrl").GetString()
                .Should().BeEmpty();
            root.GetProperty("Database").GetProperty("AutoMigrate").GetBoolean()
                .Should().BeFalse("AutoMigrate defaults to false outside explicit Render/deploy config");
            var corsOrigins = root.GetProperty("Cors").GetProperty("AllowedOrigins")
                .EnumerateArray().Select(e => e.GetString()).ToList();
            corsOrigins.Should().Contain("https://codebac.vercel.app");
        }

        File.Exists(Path.Combine(repoRoot, "scripts", "smoke-test-deploy.sh"))
            .Should().BeTrue("POSIX deployment smoke test script must exist");
        File.Exists(Path.Combine(repoRoot, "scripts", "smoke-test-deploy.ps1"))
            .Should().BeTrue("PowerShell deployment smoke test script must exist");

        deploymentDoc.Should().Contain("Database__AutoMigrate");
        deploymentDoc.Should().Contain("AiService__BaseUrl");
        deploymentDoc.Should().Contain("smoke-test-deploy");
    }

    [Fact]
    public async Task DeploymentSmokeFlow_HealthRegisterLoginLessonReadAndCodeRun()
    {
        // Use the real JWT authentication pipeline (not TestAuthHandler) to match production.
        await using var jwtFactory = new CustomWebApplicationFactory();
        using var anonClient = jwtFactory.CreateClient();

        // 1. Health check
        var healthResp = await anonClient.GetAsync("/health");
        healthResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. Register student
        var email = $"h3_smoke_{Guid.NewGuid():N}@codebac.test";
        const string password = "SmokeUser123!";
        var regResp = await anonClient.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "H3 Smoke Student",
            email,
            password,
            confirmPassword = password
        });
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // Confirm email (mirrors clicking the email verification link in production)
        await using (var scope = jwtFactory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var appUser = await userManager.FindByEmailAsync(email);
            appUser.Should().NotBeNull();
            var token = await userManager.GenerateEmailConfirmationTokenAsync(appUser!);
            var confirmResult = await userManager.ConfirmEmailAsync(appUser!, token);
            confirmResult.Succeeded.Should().BeTrue();
            var domainUser = await db.Users.FirstAsync(u => u.Id == appUser!.Id);
            domainUser.EmailVerified = true;
            await db.SaveChangesAsync();
        }

        // 3. Login
        var loginResp = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new LoginDto(email, password));
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var auth = await loginResp.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        auth!.AccessToken.Should().NotBeNullOrWhiteSpace();

        using var authedClient = jwtFactory.CreateClient();
        authedClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        // 4. One lesson read via curriculum navigation
        var subjectsResp = await authedClient.GetAsync("/api/v1/subjects");
        subjectsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var subjects = await subjectsResp.Content.ReadFromJsonAsync<List<SubjectDto>>(TestJson.Options);
        subjects.Should().NotBeEmpty();

        var unitsResp = await authedClient.GetAsync($"/api/v1/subjects/{subjects![0].Id}/units");
        unitsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var units = await unitsResp.Content.ReadFromJsonAsync<List<UnitDto>>(TestJson.Options);
        var firstLessonId = units!.SelectMany(u => u.Lessons).First().Id;

        var lessonResp = await authedClient.GetAsync($"/api/v1/lessons/{firstLessonId}");
        lessonResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var lesson = await lessonResp.Content.ReadFromJsonAsync<LessonDetailDto>(TestJson.Options);
        lesson!.Id.Should().Be(firstLessonId);

        // 5. One code run
        var runResp = await authedClient.PostAsJsonAsync("/api/v1/code/run", new
        {
            code = "print(1 + 1)",
            language = "python",
            stdin = ""
        });
        runResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var runBody = await runResp.Content.ReadAsStringAsync();
        using var runDoc = JsonDocument.Parse(runBody);
        runDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        runDoc.RootElement.GetProperty("stdout").GetString()!.Trim().Should().Be("2");
    }

    private sealed class AutoMigrateWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;

        public AutoMigrateWebApplicationFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            // UseSetting feeds host configuration before Program.cs validates its startup
            // connection string; ConfigureAppConfiguration callbacks run too late for that read.
            builder.UseSetting("DatabaseProvider", "DefaultConnection");
            builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
            builder.UseSetting("Database:AutoMigrate", "true");
            builder.UseSetting("Seed:Curriculum", "false");
            builder.UseSetting("Jwt:Key", "Integration_Test_Signing_Key_For_Jwt_Verification_Min_32_Bytes!");
            builder.UseSetting("Jwt:Issuer", "CodeBacApi");
            builder.UseSetting("Jwt:Audience", "CodeBacClient");
            builder.UseSetting("Jwt:ExpiresMinutes", "30");
            builder.UseSetting("Runner:BaseUrl", "http://localhost:8199");
            builder.UseSetting("Runner:InternalKey", "test-runner-key-minimum-32-characters-long!");
            builder.UseSetting("AiService:BaseUrl", "http://localhost:8198");
            builder.UseSetting("AiService:InternalKey", "test-ai-key-minimum-32-characters-long!!");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DatabaseProvider"] = "DefaultConnection",
                    ["ConnectionStrings:DefaultConnection"] = _connectionString,
                    ["Database:AutoMigrate"] = "true",
                    ["Seed:Curriculum"] = "false",
                    ["Jwt:Key"] = "Integration_Test_Signing_Key_For_Jwt_Verification_Min_32_Bytes!",
                    ["Jwt:Issuer"] = "CodeBacApi",
                    ["Jwt:Audience"] = "CodeBacClient",
                    ["Jwt:ExpiresMinutes"] = "30",
                    ["Runner:BaseUrl"] = "http://localhost:8199",
                    ["Runner:InternalKey"] = "test-runner-key-minimum-32-characters-long!",
                    ["AiService:BaseUrl"] = "http://localhost:8198",
                    ["AiService:InternalKey"] = "test-ai-key-minimum-32-characters-long!!"
                });
            });
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CodeBac.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root (CodeBac.slnx).");
    }
}

