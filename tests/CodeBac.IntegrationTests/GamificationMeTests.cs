using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Gamification;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Controllers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class GamificationMeTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public GamificationMeTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PointsAndBadge()
    {
        Guid studentId;
        Badge bronze;
        Badge silver;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (bronze, silver) = await EnsureMilestoneBadgesAsync(db);
            studentId = await SeedStudentAsync(db, withProfile: true, totalPoints: bronze.PointsThreshold + 50, streakCurrent: 4, streakLongest: 9);

            db.StudentBadges.Add(new StudentBadge
            {
                StudentId = studentId,
                BadgeId = bronze.Id,
                EarnedAt = DateTime.UtcNow.AddDays(-1)
            });
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/gamification/me");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var me = await resp.Content.ReadFromJsonAsync<GamificationMeDto>(TestJson.Options);
        me.Should().NotBeNull();
        me!.TotalPoints.Should().Be(bronze.PointsThreshold + 50);
        me.CurrentBadge.Should().NotBeNull();
        me.CurrentBadge!.BadgeId.Should().Be(bronze.Id);
        me.CurrentBadge.EarnedAt.Should().NotBeNull();
        me.CurrentStreak.Should().Be(4);
        me.LongestStreak.Should().Be(9);
        me.LeaderboardOptIn.Should().BeTrue();
        me.NextBadgeThreshold.Should().NotBeNull();
        me.NextBadgeThreshold!.Value.Should().BeLessThanOrEqualTo(silver.PointsThreshold);

        // Non-student roles cannot call /gamification/me
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "parent");
        (await parentClient.GetAsync("/api/v1/gamification/me"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task NextThreshold()
    {
        Guid studentId;
        int expectedLowest;
        int expectedHighest;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            await EnsureMilestoneBadgesAsync(db);
            var orderedBadges = await db.Badges.AsNoTracking().OrderBy(b => b.PointsThreshold).ToListAsync();
            expectedLowest = orderedBadges.First().PointsThreshold;
            expectedHighest = orderedBadges.Last().PointsThreshold;

            studentId = await SeedStudentAsync(db, withProfile: true, totalPoints: 0);
        }

        var client = _factory.CreateAuthenticatedClient(studentId);

        // 0 badges earned -> next threshold equals lowest badge threshold
        var initial = await (await client.GetAsync("/api/v1/gamification/me"))
            .Content.ReadFromJsonAsync<GamificationMeDto>(TestJson.Options);
        initial!.CurrentBadge.Should().BeNull();
        initial.NextBadgeThreshold.Should().Be(expectedLowest);

        // Earn ALL badges -> NextBadgeThreshold becomes null and CurrentBadge is the highest badge
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var allBadges = await db.Badges.AsNoTracking().ToListAsync();
            foreach (var b in allBadges)
            {
                db.StudentBadges.Add(new StudentBadge
                {
                    StudentId = studentId,
                    BadgeId = b.Id,
                    EarnedAt = DateTime.UtcNow
                });
            }
            var profile = await db.StudentProfiles.SingleAsync(p => p.StudentId == studentId);
            profile.TotalPoints = expectedHighest + 100;
            await db.SaveChangesAsync();
        }

        var maxed = await (await client.GetAsync("/api/v1/gamification/me"))
            .Content.ReadFromJsonAsync<GamificationMeDto>(TestJson.Options);
        maxed!.CurrentBadge.Should().NotBeNull();
        maxed.CurrentBadge!.PointsThreshold.Should().Be(expectedHighest);
        maxed.NextBadgeThreshold.Should().BeNull();
    }

    [Fact]
    public async Task NoProfile_EmptyState()
    {
        Guid studentId;
        int? expectedLowestThreshold;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            await EnsureMilestoneBadgesAsync(db);
            expectedLowestThreshold = await db.Badges
                .AsNoTracking()
                .OrderBy(b => b.PointsThreshold)
                .Select(b => (int?)b.PointsThreshold)
                .FirstOrDefaultAsync();
            studentId = await SeedStudentAsync(db, withProfile: false);
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/gamification/me");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var me = await resp.Content.ReadFromJsonAsync<GamificationMeDto>(TestJson.Options);
        me.Should().NotBeNull();
        me!.TotalPoints.Should().Be(0);
        me.CurrentBadge.Should().BeNull();
        me.NextBadgeThreshold.Should().Be(expectedLowestThreshold);
        me.CurrentStreak.Should().Be(0);
        me.LongestStreak.Should().Be(0);
        me.AllTimeRank.Should().BeNull();
        me.WeeklyRank.Should().BeNull();
        me.LeaderboardOptIn.Should().BeTrue();
    }

    [Fact]
    public async Task OwnRank()
    {
        Guid studentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db, withProfile: true, totalPoints: 2_500_000);
            db.PointsTransactions.Add(new PointsTransaction
            {
                StudentId = studentId,
                Points = 2_500_000,
                Reason = $"c10_rank:{studentId:N}",
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);

        var me = await (await client.GetAsync("/api/v1/gamification/me"))
            .Content.ReadFromJsonAsync<GamificationMeDto>(TestJson.Options);
        var allTime = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=alltime"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);
        var weekly = await (await client.GetAsync("/api/v1/gamification/leaderboard?type=weekly"))
            .Content.ReadFromJsonAsync<LeaderboardDto>(TestJson.Options);

        me!.AllTimeRank.Should().NotBeNull();
        me.AllTimeRank.Should().Be(allTime!.CurrentUserRank);
        me.WeeklyRank.Should().NotBeNull();
        me.WeeklyRank.Should().Be(weekly!.CurrentUserRank);
    }

    [Fact]
    public async Task PointsHistoryAlias()
    {
        Guid studentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db, withProfile: true, totalPoints: 30);
            db.PointsTransactions.AddRange(
                new PointsTransaction
                {
                    StudentId = studentId,
                    Points = 10,
                    Reason = $"c10_p1:{studentId:N}",
                    CreatedAt = DateTime.UtcNow.AddMinutes(-2)
                },
                new PointsTransaction
                {
                    StudentId = studentId,
                    Points = 20,
                    Reason = $"c10_p2:{studentId:N}",
                    CreatedAt = DateTime.UtcNow.AddMinutes(-1)
                });
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);

        var specResp = await client.GetAsync("/api/v1/gamification/points-history?page=1&pageSize=10");
        specResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var specPage = await specResp.Content.ReadFromJsonAsync<PagedResult<PointTransactionDto>>(TestJson.Options);

        var aliasResp = await client.GetAsync("/api/v1/gamification/points?page=1&pageSize=10");
        aliasResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var aliasPage = await aliasResp.Content.ReadFromJsonAsync<PagedResult<PointTransactionDto>>(TestJson.Options);

        specPage!.TotalCount.Should().Be(2);
        specPage.Items.Select(x => x.Id).Should().Equal(aliasPage!.Items.Select(x => x.Id));
        specPage.Items.Select(x => x.Points).Should().Equal(20, 10);

        // Pagination cap applies to spec route too
        (await client.GetAsync("/api/v1/gamification/points-history?page=1&pageSize=101"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<(Badge Bronze, Badge Silver)> EnsureMilestoneBadgesAsync(CodeBacDbContext db)
    {
        var bronze = await db.Badges.FirstOrDefaultAsync(b => b.PointsThreshold == 100);
        if (bronze is null)
        {
            bronze = new Badge
            {
                Title = $"Bronze C10 {Guid.NewGuid():N}",
                Description = "100 points",
                Level = BadgeLevel.Bronze,
                PointsThreshold = 100,
                CreatedAt = DateTime.UtcNow
            };
            db.Badges.Add(bronze);
        }

        var silver = await db.Badges.FirstOrDefaultAsync(b => b.PointsThreshold == 500);
        if (silver is null)
        {
            silver = new Badge
            {
                Title = $"Silver C10 {Guid.NewGuid():N}",
                Description = "500 points",
                Level = BadgeLevel.Silver,
                PointsThreshold = 500,
                CreatedAt = DateTime.UtcNow
            };
            db.Badges.Add(silver);
        }

        await db.SaveChangesAsync();
        return (bronze, silver);
    }

    private static async Task<Guid> SeedStudentAsync(
        CodeBacDbContext db,
        bool withProfile,
        int totalPoints = 0,
        int streakCurrent = 0,
        int streakLongest = 0)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c10_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C10 Student {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });

        if (withProfile)
        {
            db.StudentProfiles.Add(new StudentProfile
            {
                StudentId = id,
                TotalPoints = totalPoints,
                LeaderboardOptIn = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        if (streakCurrent > 0 || streakLongest > 0)
        {
            db.Streaks.Add(new Streak
            {
                StudentId = id,
                CurrentStreak = streakCurrent,
                LongestStreak = streakLongest,
                LastLoginDate = DateOnly.FromDateTime(DateTime.UtcNow)
            });
        }

        await db.SaveChangesAsync();
        return id;
    }
}
