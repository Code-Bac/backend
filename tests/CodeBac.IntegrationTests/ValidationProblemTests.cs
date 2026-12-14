using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using FluentAssertions;

namespace CodeBac.IntegrationTests;

public class ValidationProblemTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ValidationProblemTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ModelState_IsNormalised()
    {
        var client = _factory.CreateClient();

        // Trigger [ApiController] DataAnnotations + JSON enum binding validation errors.
        var response = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "",
            email = "not-an-email",
            password = "short",
            gender = "InvalidGender"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        root.GetProperty("type").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("status").GetInt32().Should().Be(400);
        root.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
        root.GetProperty("detail").GetString().Should().NotBeNullOrWhiteSpace();

        var bodyCorrelationId = root.GetProperty("correlationId").GetString();
        bodyCorrelationId.Should().NotBeNullOrWhiteSpace();
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be(bodyCorrelationId);

        var errors = root.GetProperty("errors");
        errors.ValueKind.Should().Be(JsonValueKind.Object);
        errors.EnumerateObject().Should().NotBeEmpty();
        foreach (var field in errors.EnumerateObject())
        {
            field.Value.ValueKind.Should().Be(JsonValueKind.Array);
            field.Value.GetArrayLength().Should().BeGreaterThan(0);
        }
    }

    [Fact]
    public async Task IdentityFailures_AreNormalisedToProblemDetails()
    {
        var client = _factory.CreateClient();

        // Passes DataAnnotations (MinLength=8) but fails ASP.NET Identity password complexity.
        var response = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Valid Student",
            email = $"weakpw_{Guid.NewGuid():N}@codebac.test",
            password = "alllowercasepassword",
            confirmPassword = "alllowercasepassword"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(400);
        root.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);

        var errors = root.GetProperty("errors");
        errors.ValueKind.Should().Be(JsonValueKind.Object);
        errors.EnumerateObject().Should().NotBeEmpty();
    }
}

