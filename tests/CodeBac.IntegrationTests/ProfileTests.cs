using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ProfileTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ProfileTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData(UserRole.Parent, "parent")]
    [InlineData(UserRole.Admin, "admin")]
    [InlineData(UserRole.Reviewer, "reviewer")]
    public async Task NonStudent_CannotSetLeaderboardOptIn(UserRole roleEnum, string roleClaim)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = userId,
            FullName = $"NonStudent {roleClaim}",
            Email = $"noopt_{roleClaim}_{userId:N}@codebac.org",
            Role = roleEnum,
            EmailVerified = true,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(userId, role: roleClaim);

        var response = await client.PutAsJsonAsync("/api/v1/users/profile", new
        {
            fullName = "Should Not Apply",
            leaderboardOptIn = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.Forbidden);
    }
}

