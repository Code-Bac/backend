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
    public async Task NewStudent_AppearsOnBothBoards()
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
    public async Task OptOut_Removes()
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

        // Excluded from both all-time and weekly boards, and own rank becomes null
        var afterAll = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        afterAll!.Entries.Should().NotContain(e => e.StudentId == studentId);
        afterAll.CurrentUserRank.Should().BeNull();

        var afterWeekly = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        afterWeekly!.Entries.Should().NotContain(e => e.StudentId == studentId);
        afterWeekly.CurrentUserRank.Should().BeNull();
    }

    [Fact]
    public async Task OptIn_Restores()
    {
        var studentId = await RegisterStudentWithHighPointsAsync();
        var client = _factory.CreateAuthenticatedClient(studentId);

        // Opt out first
        (await client.PutAsJsonAsync("/api/v1/users/profile", new { leaderboardOptIn = false }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var whileOut = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        whileOut!.Entries.Should().NotContain(e => e.StudentId == studentId);

        // Opt back in
        (await client.PutAsJsonAsync("/api/v1/users/profile", new { leaderboardOptIn = true }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var meRestored = await (await client.GetAsync("/api/v1/users/me"))
            .Content.ReadFromJsonAsync<UserProfileDto>(TestJson.Options);
        meRestored!.LeaderboardOptIn.Should().BeTrue();

        var allTime = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        allTime!.Entries.Should().Contain(e => e.StudentId == studentId);
        allTime.CurrentUserRank.Should().NotBeNull();

        var weekly = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        weekly!.Entries.Should().Contain(e => e.StudentId == studentId);
        weekly.CurrentUserRank.Should().NotBeNull();
    }

    [Fact]
    public async Task Migration_PreservesExistingOptOut()
    {
        var optedOutStudentId = await RegisterStudentWithHighPointsAsync();
        var optedOutClient = _factory.CreateAuthenticatedClient(optedOutStudentId);

        // Explicitly opt out
        (await optedOutClient.PutAsJsonAsync("/api/v1/users/profile", new { leaderboardOptIn = false }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Verify the database column default is TRUE for new rows while existing false row stays false
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var defaultUserId = Guid.NewGuid();
        var defaultProfileId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "USERS" (user_id, full_name, email, gender, role, email_verified, is_active, created_at)
            VALUES ({defaultUserId}, 'SQL Default Student', {$"sqldef_{defaultUserId:N}@codebac.test"}, 'Male', 'Student', TRUE, TRUE, NOW());
            INSERT INTO "STUDENT_PROFILES" (student_profile_id, student_id, total_points, created_at)
            VALUES ({defaultProfileId}, {defaultUserId}, 0, NOW());
            """);

        var insertedDefault = await db.StudentProfiles
            .AsNoTracking()
            .SingleAsync(p => p.StudentId == defaultUserId);
        insertedDefault.LeaderboardOptIn.Should().BeTrue("database default for leaderboard_opt_in must be TRUE");

        var preservedOptOut = await db.StudentProfiles
            .AsNoTracking()
            .SingleAsync(p => p.StudentId == optedOutStudentId);
        preservedOptOut.LeaderboardOptIn.Should().BeFalse("explicit opt-out must not be flipped");
    }

    [Fact]
    public async Task OwnRank_IsReturned()
    {
        var studentId = await RegisterStudentWithHighPointsAsync();
        var client = _factory.CreateAuthenticatedClient(studentId);

        var allTime = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        allTime.Should().NotBeNull();
        var allTimeEntry = allTime!.Entries.Single(e => e.StudentId == studentId);
        allTime.CurrentUserRank.Should().Be(allTimeEntry.Rank);

        var weekly = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        weekly.Should().NotBeNull();
        var weeklyEntry = weekly!.Entries.Single(e => e.StudentId == studentId);
        weekly.CurrentUserRank.Should().Be(weeklyEntry.Rank);

        // Student with 0 points who may fall outside Top 50 still receives their exact all-time rank
        var lowPointsClient = _authFactory.CreateClient();
        var lowEmail = $"lb_low_{Guid.NewGuid():N}@codebac.test";
        (await lowPointsClient.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Low Points Student",
            email = lowEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        })).StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var lowUser = await db.Users.SingleAsync(u => u.Email == lowEmail);
        var lowClient = _factory.CreateAuthenticatedClient(lowUser.Id);

        var lowAllTime = await (await lowClient.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        lowAllTime!.CurrentUserRank.Should().NotBeNull();
        lowAllTime.CurrentUserRank!.Value.Should().BeGreaterThan(allTimeEntry.Rank);

        // No weekly transactions yet -> weekly rank is null
        var lowWeekly = await (await lowClient.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        lowWeekly!.CurrentUserRank.Should().BeNull();
    }
}
