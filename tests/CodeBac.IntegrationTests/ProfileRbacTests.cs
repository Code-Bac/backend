using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;

namespace CodeBac.IntegrationTests;

public class ProfileRbacTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ProfileRbacTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData(UserRole.Student, "student")]
    [InlineData(UserRole.Parent, "parent")]
    [InlineData(UserRole.Admin, "admin")]
    [InlineData(UserRole.Reviewer, "reviewer")]
    public async Task AllFourRoles_CanReadAndUpdateOwnProfile(UserRole roleEnum, string roleClaim)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var userId = Guid.NewGuid();
        var email = $"a5_{roleClaim}_{userId:N}@codebac.org";
        db.Users.Add(new User
        {
            Id = userId,
            FullName = $"Original {roleClaim}",
            Email = email,
            Role = roleEnum,
            EmailVerified = true,
            IsActive = true
        });
        if (roleEnum == UserRole.Student)
        {
            db.StudentProfiles.Add(new StudentProfile { StudentId = userId, TotalPoints = 15 });
        }
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(userId, role: roleClaim);

        // 1. Read own profile
        var getResp = await client.GetAsync("/api/v1/users/me");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var rawGet = await getResp.Content.ReadAsStringAsync();
        using var getDoc = JsonDocument.Parse(rawGet);
        var profile = await getResp.Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        profile.Should().NotBeNull();
        profile!.UserId.Should().Be(userId);
        profile.Role.Should().Be(roleClaim);

        if (roleEnum == UserRole.Student)
        {
            profile.TotalPoints.Should().Be(15);
            profile.LeaderboardOptIn.Should().BeTrue();
        }
        else
        {
            getDoc.RootElement.TryGetProperty("leaderboardOptIn", out _).Should().BeFalse(
                "non-students must not see student-only leaderboardOptIn");
            getDoc.RootElement.TryGetProperty("totalPoints", out _).Should().BeFalse(
                "non-students must not see student-only totalPoints");
            profile.LeaderboardOptIn.Should().BeNull();
            profile.TotalPoints.Should().BeNull();
        }

        // 2. Update fullName and optional gender
        var putResp = await client.PutAsJsonAsync("/api/v1/users/profile", new
        {
            fullName = $"Updated {roleClaim}",
            gender = "Female"
        });
        putResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var updated = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        updated.FullName.Should().Be($"Updated {roleClaim}");
        updated.Gender.Should().Be(GenderType.Female);
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("admin")]
    [InlineData("reviewer")]
    public async Task StudentOnlyEndpoints_RemainForbiddenForNonStudents(string roleClaim)
    {
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: roleClaim);

        (await client.GetAsync("/api/v1/users/me/linking-code")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync("/api/v1/users/me/dashboard")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.DeleteAsync("/api/v1/users/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task StudentWithoutProfileRow_StillReturnsLeaderboardOptInTrue()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            FullName = "Profileless Student",
            Email = $"noprofile_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            EmailVerified = true,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var client = _factory.CreateAuthenticatedClient(studentId, role: "student");
        var resp = await client.GetAsync("/api/v1/users/me");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        dto!.LeaderboardOptIn.Should().BeTrue();
    }
}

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
