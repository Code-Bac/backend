using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace CodeBac.IntegrationTests;

public class CorrelationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CorrelationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ErrorResponse_ContainsCorrelationId()
    {
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());
        var customCorrelationId = $"trace-{Guid.NewGuid():N}";

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/lessons/{Guid.NewGuid()}");
        request.Headers.Add("X-Correlation-Id", customCorrelationId);

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be(customCorrelationId);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be(customCorrelationId);

        // Without an explicit request header, the generated header and JSON field still match.
        var autoResponse = await client.GetAsync("/api/v1/glossary?page=0");
        autoResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var generatedHeader = autoResponse.Headers.GetValues("X-Correlation-Id").Single();
        generatedHeader.Should().NotBeNullOrWhiteSpace();

        using var autoDoc = JsonDocument.Parse(await autoResponse.Content.ReadAsStringAsync());
        autoDoc.RootElement.GetProperty("correlationId").GetString().Should().Be(generatedHeader);

        // Overlong or non-ASCII client headers are sanitized to a fresh GUID without failing Kestrel.
        using var badRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/glossary?page=0");
        badRequest.Headers.TryAddWithoutValidation("X-Correlation-Id", "bad-non-ascii-\u00e9-" + new string('x', 200));
        var badHeaderResponse = await client.SendAsync(badRequest);
        badHeaderResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var sanitizedHeader = badHeaderResponse.Headers.GetValues("X-Correlation-Id").Single();
        Guid.TryParse(sanitizedHeader, out _).Should().BeTrue();
        using var sanitizedDoc = JsonDocument.Parse(await badHeaderResponse.Content.ReadAsStringAsync());
        sanitizedDoc.RootElement.GetProperty("correlationId").GetString().Should().Be(sanitizedHeader);
    }
}

