using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Gamification;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Controllers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class LeaderboardTests : IClassFixture<CustomWebApplicationFactory>, IClassFixture<TestWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _authFactory;
    private readonly TestWebApplicationFactory _factory;

    public LeaderboardTests(CustomWebApplicationFactory authFactory, TestWebApplicationFactory factory)
    {
        _authFactory = authFactory;
        _factory = factory;
    }

    private async Task<Guid> RegisterStudentWithHighPointsAsync()
    {
        var authClient = _authFactory.CreateClient();
        var email = $"lb_student_{Guid.NewGuid():N}@codebac.test";
        var regResp = await authClient.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = $"Leaderboard Student {Guid.NewGuid():N}",
            email,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var user = await db.Users.SingleAsync(u => u.Email == email);
        var profile = await db.StudentProfiles.SingleAsync(p => p.StudentId == user.Id);

        // Give high points so the student ranks inside TopCount even in shared test DB runs,
        // without touching LeaderboardOptIn (verifying the registration default is true).
        profile.TotalPoints = 1_000_000;
        db.PointsTransactions.Add(new PointsTransaction
        {
            StudentId = user.Id,
            Points = 1_000_000,
            Reason = $"lb_seed:{user.Id:N}",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return user.Id;
    }

    [Fact]
    public async Task NewStudent_ParticipatesByDefault()
    {
        var studentId = await RegisterStudentWithHighPointsAsync();
        var client = _factory.CreateAuthenticatedClient(studentId);

        var meResp = await client.GetAsync("/api/v1/users/me");
        meResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var me = await meResp.Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        me!.LeaderboardOptIn.Should().BeTrue();

        var allTime = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        allTime!.Entries.Should().Contain(e => e.StudentId == studentId);

        var weekly = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        weekly!.Entries.Should().Contain(e => e.StudentId == studentId);
    }

    [Fact]
    public async Task OptOut_RemovesStudentFromBothBoards()
    {
        var studentId = await RegisterStudentWithHighPointsAsync();
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Confirm initially present on both boards
        var initialAll = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        initialAll!.Entries.Should().Contain(e => e.StudentId == studentId);

        // Opt out via profile update
        var optOutResp = await client.PutAsJsonAsync("/api/v1/users/profile", new
        {
            leaderboardOptIn = false
        });
        optOutResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var meAfter = await (await client.GetAsync("/api/v1/users/me"))
            .Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        meAfter!.LeaderboardOptIn.Should().BeFalse();

        // Excluded from both all-time and weekly boards
        var afterAll = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        afterAll!.Entries.Should().NotContain(e => e.StudentId == studentId);

        var afterWeekly = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        afterWeekly!.Entries.Should().NotContain(e => e.StudentId == studentId);
    }
}
