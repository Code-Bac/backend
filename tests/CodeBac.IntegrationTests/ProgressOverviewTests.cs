using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ProgressOverviewTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ProgressOverviewTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MatchesProgressRows()
    {
        Guid studentId;
        Guid unitAId;
        Guid unitBId;
        Guid deletedUnitId;
        int expectedGlobalTotalLessons;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db);

            var subject = new Subject
            {
                Id = Guid.NewGuid(),
                TitleAr = "مادة التقدم",
                TitleEn = $"Progress Subject {Guid.NewGuid():N}",
                CreatedAt = DateTime.UtcNow
            };
            var unitA = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = "الوحدة الأولى",
                TitleEn = "Unit A",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            var unitB = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = "الوحدة الثانية",
                TitleEn = "Unit B",
                OrderIndex = 2,
                CreatedAt = DateTime.UtcNow
            };
            var deletedUnit = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = "وحدة محذوفة",
                TitleEn = "Deleted Unit",
                OrderIndex = 3,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };

            var a1 = new Lesson { Id = Guid.NewGuid(), UnitId = unitA.Id, TitleAr = "أ1", TitleEn = "A1", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var a2 = new Lesson { Id = Guid.NewGuid(), UnitId = unitA.Id, TitleAr = "أ2", TitleEn = "A2", OrderIndex = 2, CreatedAt = DateTime.UtcNow };
            var aDeleted = new Lesson
            {
                Id = Guid.NewGuid(),
                UnitId = unitA.Id,
                TitleAr = "أ محذوف",
                TitleEn = "A Deleted",
                OrderIndex = 3,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };
            var b1 = new Lesson { Id = Guid.NewGuid(), UnitId = unitB.Id, TitleAr = "ب1", TitleEn = "B1", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var b2 = new Lesson { Id = Guid.NewGuid(), UnitId = unitB.Id, TitleAr = "ب2", TitleEn = "B2", OrderIndex = 2, CreatedAt = DateTime.UtcNow };
            var delUnitLesson = new Lesson { Id = Guid.NewGuid(), UnitId = deletedUnit.Id, TitleAr = "ح1", TitleEn = "D1", OrderIndex = 1, CreatedAt = DateTime.UtcNow };

            db.Subjects.Add(subject);
            db.Units.AddRange(unitA, unitB, deletedUnit);
            db.Lessons.AddRange(a1, a2, aDeleted, b1, b2, delUnitLesson);

            db.Progresses.AddRange(
                new Progress { StudentId = studentId, LessonId = a1.Id, Status = ProgressStatus.Completed, CompletionPercentage = 100m, CreatedAt = DateTime.UtcNow },
                new Progress { StudentId = studentId, LessonId = a2.Id, Status = ProgressStatus.InProgress, CompletionPercentage = 40m, CreatedAt = DateTime.UtcNow },
                new Progress { StudentId = studentId, LessonId = aDeleted.Id, Status = ProgressStatus.Completed, CompletionPercentage = 100m, CreatedAt = DateTime.UtcNow },
                new Progress { StudentId = studentId, LessonId = b1.Id, Status = ProgressStatus.Completed, CompletionPercentage = 100m, CreatedAt = DateTime.UtcNow },
                new Progress { StudentId = studentId, LessonId = delUnitLesson.Id, Status = ProgressStatus.Completed, CompletionPercentage = 100m, CreatedAt = DateTime.UtcNow });

            await db.SaveChangesAsync();

            unitAId = unitA.Id;
            unitBId = unitB.Id;
            deletedUnitId = deletedUnit.Id;
            expectedGlobalTotalLessons = await db.Lessons
                .CountAsync(l => !l.IsDeleted && !l.Unit.IsDeleted && !l.Unit.Subject.IsDeleted);
        }

        // Non-student role cannot access student progress overview
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "parent");
        (await parentClient.GetAsync("/api/v1/progress/overview"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/progress/overview");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var overview = await resp.Content.ReadFromJsonAsync<ProgressOverviewDto>(TestJson.Options);
        overview.Should().NotBeNull();
        overview!.Units.Should().NotContain(u => u.UnitId == deletedUnitId);

        var uA = overview.Units.Single(u => u.UnitId == unitAId);
        uA.TotalLessons.Should().Be(2);
        uA.CompletedLessons.Should().Be(1);
        uA.InProgressLessons.Should().Be(1);
        uA.CompletionPercentage.Should().Be(50.0m);

        var uB = overview.Units.Single(u => u.UnitId == unitBId);
        uB.TotalLessons.Should().Be(2);
        uB.CompletedLessons.Should().Be(1);
        uB.InProgressLessons.Should().Be(0);
        uB.CompletionPercentage.Should().Be(50.0m);

        overview.CompletedLessons.Should().Be(2);
        overview.InProgressLessons.Should().Be(1);
        overview.TotalLessons.Should().Be(expectedGlobalTotalLessons);
        overview.Units.Sum(u => u.TotalLessons).Should().Be(expectedGlobalTotalLessons);
        overview.OverallCompletionPercentage.Should().Be(Math.Round(2 * 100.0m / expectedGlobalTotalLessons, 1));
    }

    [Fact]
    public async Task PointsMatchLedger()
    {
        Guid studentId;
        Guid bronzeId;
        int? expectedNextThreshold;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

            var bronze = await db.Badges.FirstOrDefaultAsync(b => b.PointsThreshold == 100);
            if (bronze is null)
            {
                bronze = new Badge
                {
                    Title = $"C14 Bronze {Guid.NewGuid():N}",
                    Description = "100 points",
                    Level = BadgeLevel.Bronze,
                    PointsThreshold = 100,
                    CreatedAt = DateTime.UtcNow
                };
                db.Badges.Add(bronze);
            }

            if (!await db.Badges.AnyAsync(b => b.PointsThreshold > 140))
            {
                db.Badges.Add(new Badge
                {
                    Title = $"C14 Silver {Guid.NewGuid():N}",
                    Description = "500 points",
                    Level = BadgeLevel.Silver,
                    PointsThreshold = 500,
                    CreatedAt = DateTime.UtcNow
                });
            }
            await db.SaveChangesAsync();
            bronzeId = bronze.Id;

            studentId = await SeedStudentAsync(db, withProfile: true);

            db.Streaks.Add(new Streak
            {
                StudentId = studentId,
                CurrentStreak = 3,
                LongestStreak = 7,
                LastLoginDate = DateOnly.FromDateTime(DateTime.UtcNow),
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var pointsSvc = scope.ServiceProvider.GetRequiredService<IPointsService>();
            await pointsSvc.AwardBatchOnceAsync(
                studentId,
                [
                    (60, $"c14_1:{studentId:N}"),
                    (80, $"c14_2:{studentId:N}")
                ],
                DateTime.UtcNow);

            var ledgerSum = await db.PointsTransactions
                .Where(t => t.StudentId == studentId)
                .SumAsync(t => t.Points);
            ledgerSum.Should().Be(140);

            var earnedIds = await db.StudentBadges
                .Where(sb => sb.StudentId == studentId)
                .Select(sb => sb.BadgeId)
                .ToListAsync();

            expectedNextThreshold = await db.Badges
                .Where(b => !earnedIds.Contains(b.Id))
                .OrderBy(b => b.PointsThreshold)
                .Select(b => (int?)b.PointsThreshold)
                .FirstOrDefaultAsync();
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/progress/overview");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var overview = await resp.Content.ReadFromJsonAsync<ProgressOverviewDto>(TestJson.Options);
        overview.Should().NotBeNull();
        overview!.TotalPoints.Should().Be(140);
        overview.CurrentStreak.Should().Be(3);
        overview.LongestStreak.Should().Be(7);
        overview.EarnedBadges.Should().Contain(b => b.BadgeId == bronzeId);
        overview.CurrentBadge.Should().NotBeNull();
        overview.CurrentBadge!.PointsThreshold.Should().Be(overview.EarnedBadges.Max(b => b.PointsThreshold));
        overview.NextBadgeThreshold.Should().Be(expectedNextThreshold);
    }

    [Fact]
    public async Task NewStudent_Zeroed()
    {
        Guid studentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            studentId = await SeedStudentAsync(db, withProfile: false);
        }

        var client = _factory.CreateAuthenticatedClient(studentId);
        var resp = await client.GetAsync("/api/v1/progress/overview");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var overview = await resp.Content.ReadFromJsonAsync<ProgressOverviewDto>(TestJson.Options);
        overview.Should().NotBeNull();
        overview!.CompletedLessons.Should().Be(0);
        overview.InProgressLessons.Should().Be(0);
        overview.OverallCompletionPercentage.Should().Be(0m);
        overview.TotalPoints.Should().Be(0);
        overview.CurrentStreak.Should().Be(0);
        overview.LongestStreak.Should().Be(0);
        overview.CurrentBadge.Should().BeNull();
        overview.EarnedBadges.Should().BeEmpty();
        overview.Units.Should().OnlyContain(u =>
            u.CompletedLessons == 0 &&
            u.InProgressLessons == 0 &&
            u.CompletionPercentage == 0m);
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db, bool withProfile = true)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c14_{id:N}@codebac.test",
            Role = UserRole.Student,
            FullName = $"C14 Student {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });

        if (withProfile)
        {
            db.StudentProfiles.Add(new StudentProfile
            {
                StudentId = id,
                TotalPoints = 0,
                LeaderboardOptIn = true,
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        return id;
    }
}

