using System.Net;
using System.Text.Json;
using CodeBac.Application.Common;
using FluentAssertions;

namespace CodeBac.IntegrationTests;

public class PaginationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public PaginationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("/api/v1/glossary?page=1&pageSize=101", "student")]
    [InlineData("/api/v1/community/posts?page=1&pageSize=101", "student")]
    [InlineData("/api/v1/admin/users?page=1&pageSize=101", "admin")]
    [InlineData("/api/v1/gamification/points?page=1&pageSize=101", "student")]
    [InlineData("/api/v1/progress/weak-topics?page=1&pageSize=101", "student")]
    public async Task PageSize_AboveCap_IsRejected(string url, string role)
    {
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: role);
        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
        doc.RootElement.GetProperty("title").GetString().Should().Be(ErrorCodes.ValidationError);
    }

    [Theory]
    [InlineData("/api/v1/glossary?page=1&pageSize=100", "student")]
    [InlineData("/api/v1/community/posts?page=1&pageSize=100", "student")]
    [InlineData("/api/v1/admin/users?page=1&pageSize=100", "admin")]
    [InlineData("/api/v1/gamification/points?page=1&pageSize=100", "student")]
    [InlineData("/api/v1/progress/weak-topics?page=1&pageSize=100", "student")]
    public async Task PageSize_AtCap100_IsAcceptedWithoutClamping(string url, string role)
    {
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: role);
        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("pageSize").GetInt32().Should().Be(100);
    }

    [Theory]
    [InlineData("/api/v1/glossary?page=0&pageSize=10", "student")]
    [InlineData("/api/v1/glossary?page=1&pageSize=0", "student")]
    [InlineData("/api/v1/admin/users?page=-1&pageSize=10", "admin")]
    [InlineData("/api/v1/community/posts?page=1&pageSize=-5", "student")]
    public async Task InvalidPageOrPageSize_ReturnsValidationError(string url, string role)
    {
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: role);
        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
    }
}

