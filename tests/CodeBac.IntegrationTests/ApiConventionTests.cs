using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Community;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ApiConventionTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ApiConventionTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CodeLanguages_AreConfigurable()
    {
        using var customFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Runner:SupportedLanguages:0"] = "javascript",
                    ["Runner:SupportedLanguages:1"] = "python"
                });
            });
        });

        var client = customFactory.CreateClient();
        var response = await client.GetAsync("/api/v1/code/languages");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var languages = await response.Content.ReadFromJsonAsync<List<string>>(TestJson.Options);
        languages.Should().NotBeNull();
        languages.Should().Equal("javascript", "python");

        using var removedPythonFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Runner:SupportedLanguages:0"] = "cpp"
                });
            });
        });

        var cppClient = removedPythonFactory.CreateClient();
        var cppResponse = await cppClient.GetAsync("/api/v1/code/languages");
        cppResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var cppLanguages = await cppResponse.Content.ReadFromJsonAsync<List<string>>(TestJson.Options);
        cppLanguages.Should().Equal("cpp");
    }

    [Fact]
    public async Task JsonConventions_UseCamelCaseAndIso8601UtcTimestamps()
    {
        var studentId = Guid.NewGuid();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.Users.Add(new User
            {
                Id = studentId,
                FullName = "Json Convention Student",
                Email = $"json_{studentId:N}@codebac.test",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var createResp = await client.PostAsJsonAsync(
            "/api/v1/community/posts",
            new CreatePostRequest("CamelCase Check", "Testing camelCase JSON and ISO-8601 UTC timestamps.", null),
            TestJson.Options);

        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var raw = await createResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        root.TryGetProperty("createdAt", out var createdAtEl).Should().BeTrue("properties must be camelCase");
        root.TryGetProperty("CreatedAt", out _).Should().BeFalse();

        var timestamp = createdAtEl.GetString();
        timestamp.Should().NotBeNullOrWhiteSpace();
        timestamp.Should().EndWith("Z", "timestamps must be ISO-8601 UTC");
        DateTime.TryParse(
            timestamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed).Should().BeTrue();
        parsed.Kind.Should().Be(DateTimeKind.Utc);
    }
}

