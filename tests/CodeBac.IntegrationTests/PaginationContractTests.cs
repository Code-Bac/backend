using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json;

namespace CodeBac.IntegrationTests;

public class PaginationContractTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public PaginationContractTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("/api/v1/glossary", "student")]
    [InlineData("/api/v1/community/posts", "student")]
    [InlineData("/api/v1/admin/users", "admin")]
    [InlineData("/api/v1/gamification/points", "student")]
    [InlineData("/api/v1/progress/weak-topics", "student")]
    public async Task AllListEndpoints_ReturnPagedResultEnvelope(string endpoint, string role)
    {
        var userId = Guid.NewGuid();
        if (string.Equals(role, "student", StringComparison.OrdinalIgnoreCase))
        {
            await SeedStudentAsync(userId);
        }

        var client = _factory.CreateAuthenticatedClient(userId, role: role);
        var response = await client.GetAsync(endpoint);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        root.ValueKind.Should().Be(JsonValueKind.Object);
        root.TryGetProperty("items", out var items).Should().BeTrue($"{endpoint} must serialize camelCase 'items'");
        items.ValueKind.Should().Be(JsonValueKind.Array);

        root.TryGetProperty("page", out var page).Should().BeTrue($"{endpoint} must serialize 'page'");
        page.GetInt32().Should().Be(1);

        root.TryGetProperty("pageSize", out var pageSize).Should().BeTrue($"{endpoint} must serialize 'pageSize'");
        pageSize.GetInt32().Should().Be(20);

        root.TryGetProperty("totalCount", out var totalCount).Should().BeTrue($"{endpoint} must serialize 'totalCount'");
        totalCount.GetInt32().Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task PaginatedEndpoints_SliceItemsAndPreserveTotalCount()
    {
        var studentId = Guid.NewGuid();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        db.Users.Add(new User
        {
            Id = studentId,
            FullName = "Paging Student",
            Email = $"paging_{studentId:N}@codebac.test",
            Role = UserRole.Student,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });

        for (var i = 0; i < 3; i++)
        {
            db.PointsTransactions.Add(new PointsTransaction
            {
                StudentId = studentId,
                Points = 10 + i,
                Reason = $"paging_tx_{i}_{Guid.NewGuid():N}",
                CreatedAt = DateTime.UtcNow.AddMinutes(i)
            });
        }

        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId);
        var page1 = await client.GetAsync("/api/v1/gamification/points?page=1&pageSize=2");
        page1.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc1 = JsonDocument.Parse(await page1.Content.ReadAsStringAsync());
        doc1.RootElement.GetProperty("page").GetInt32().Should().Be(1);
        doc1.RootElement.GetProperty("pageSize").GetInt32().Should().Be(2);
        doc1.RootElement.GetProperty("totalCount").GetInt32().Should().Be(3);
        doc1.RootElement.GetProperty("items").GetArrayLength().Should().Be(2);

        var page2 = await client.GetAsync("/api/v1/gamification/points?page=2&pageSize=2");
        page2.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc2 = JsonDocument.Parse(await page2.Content.ReadAsStringAsync());
        doc2.RootElement.GetProperty("page").GetInt32().Should().Be(2);
        doc2.RootElement.GetProperty("pageSize").GetInt32().Should().Be(2);
        doc2.RootElement.GetProperty("totalCount").GetInt32().Should().Be(3);
        doc2.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    private async Task SeedStudentAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        db.Users.Add(new User
        {
            Id = userId,
            FullName = "Contract Student",
            Email = $"contract_{userId:N}@codebac.test",
            Role = UserRole.Student,
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }
}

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
