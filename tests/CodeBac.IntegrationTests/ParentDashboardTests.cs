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

public class ParentDashboardTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ParentDashboardTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ParentOnly()
    {
        var (parentId, studentId) = await SeedLinkedPairAsync();

        var studentClient = _factory.CreateAuthenticatedClient(studentId, role: "student");
        (await studentClient.GetAsync($"/api/v1/parent/students/{studentId}/dashboard"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var adminClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "admin");
        (await adminClient.GetAsync($"/api/v1/parent/students/{studentId}/dashboard"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var parentClient = _factory.CreateAuthenticatedClient(parentId, role: "parent");
        (await parentClient.GetAsync($"/api/v1/parent/students/{studentId}/dashboard"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task LinkedStudentOnly()
    {
        var (parentId, linkedStudentId) = await SeedLinkedPairAsync();
        Guid unlinkedStudentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            unlinkedStudentId = await SeedUserAsync(db, UserRole.Student);
        }

        var parentClient = _factory.CreateAuthenticatedClient(parentId, role: "parent");

        (await parentClient.GetAsync($"/api/v1/parent/students/{linkedStudentId}/dashboard"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await parentClient.GetAsync($"/api/v1/parent/students/{unlinkedStudentId}/dashboard"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await parentClient.GetAsync($"/api/v1/parent/students/{Guid.NewGuid()}/dashboard"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PayloadMatchesProgressOverview()
    {
        var (parentId, studentId) = await SeedLinkedPairAsync();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

            if (!await db.Badges.AnyAsync(b => b.PointsThreshold == 100))
            {
                db.Badges.Add(new Badge
                {
                    Title = $"C15 Bronze {Guid.NewGuid():N}",
                    Description = "100 points",
                    Level = BadgeLevel.Bronze,
                    PointsThreshold = 100,
                    CreatedAt = DateTime.UtcNow
                });
            }

            var subject = new Subject
            {
                Id = Guid.NewGuid(),
                TitleAr = "مادة ولي الأمر",
                TitleEn = $"C15 Subject {Guid.NewGuid():N}",
                CreatedAt = DateTime.UtcNow
            };
            var unit = new Unit
            {
                Id = Guid.NewGuid(),
                SubjectId = subject.Id,
                TitleAr = "وحدة",
                TitleEn = "C15 Unit",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            var l1 = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د1", TitleEn = "L1", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
            var l2 = new Lesson { Id = Guid.NewGuid(), UnitId = unit.Id, TitleAr = "د2", TitleEn = "L2", OrderIndex = 2, CreatedAt = DateTime.UtcNow };
            db.Subjects.Add(subject);
            db.Units.Add(unit);
            db.Lessons.AddRange(l1, l2);

            db.Progresses.AddRange(
                new Progress { StudentId = studentId, LessonId = l1.Id, Status = ProgressStatus.Completed, CompletionPercentage = 100m, CreatedAt = DateTime.UtcNow },
                new Progress { StudentId = studentId, LessonId = l2.Id, Status = ProgressStatus.InProgress, CompletionPercentage = 50m, CreatedAt = DateTime.UtcNow });

            db.Streaks.Add(new Streak
            {
                StudentId = studentId,
                CurrentStreak = 5,
                LongestStreak = 12,
                LastLoginDate = DateOnly.FromDateTime(DateTime.UtcNow),
                CreatedAt = DateTime.UtcNow
            });

            await db.SaveChangesAsync();

            var pointsSvc = scope.ServiceProvider.GetRequiredService<IPointsService>();
            await pointsSvc.AwardOnceAsync(studentId, 150, $"c15_award:{studentId:N}", DateTime.UtcNow);
        }

        var studentClient = _factory.CreateAuthenticatedClient(studentId, role: "student");
        var parentClient = _factory.CreateAuthenticatedClient(parentId, role: "parent");

        var studentResp = await studentClient.GetAsync("/api/v1/progress/overview");
        studentResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var studentOverview = await studentResp.Content.ReadFromJsonAsync<ProgressOverviewDto>(TestJson.Options);

        var parentResp = await parentClient.GetAsync($"/api/v1/parent/students/{studentId}/dashboard");
        parentResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var parentOverview = await parentResp.Content.ReadFromJsonAsync<ProgressOverviewDto>(TestJson.Options);

        parentOverview.Should().NotBeNull();
        parentOverview.Should().BeEquivalentTo(studentOverview);
    }

    [Fact]
    public async Task NoMutations()
    {
        var (parentId, studentId) = await SeedLinkedPairAsync();
        var parentClient = _factory.CreateAuthenticatedClient(parentId, role: "parent");
        var uri = $"/api/v1/parent/students/{studentId}/dashboard";

        (await parentClient.PostAsync(uri, JsonContent.Create(new { totalPoints = 999 })))
            .StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        (await parentClient.PutAsync(uri, JsonContent.Create(new { totalPoints = 999 })))
            .StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        using var patchReq = new HttpRequestMessage(HttpMethod.Patch, uri)
        {
            Content = JsonContent.Create(new { totalPoints = 999 })
        };
        (await parentClient.SendAsync(patchReq))
            .StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        (await parentClient.DeleteAsync(uri))
            .StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    private async Task<(Guid ParentId, Guid StudentId)> SeedLinkedPairAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var parentId = await SeedUserAsync(db, UserRole.Parent);
        var studentId = await SeedUserAsync(db, UserRole.Student);

        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            LeaderboardOptIn = true,
            CreatedAt = DateTime.UtcNow
        });

        db.ParentStudentRelationships.Add(new ParentStudentRelationship
        {
            ParentId = parentId,
            StudentId = studentId,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
        return (parentId, studentId);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"c15_{id:N}@codebac.test",
            Role = role,
            FullName = $"C15 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }
}

