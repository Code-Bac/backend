using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AdminRestoreTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminRestoreTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RestoredContent_IsVisible()
    {
        Guid adminId;
        Guid studentId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            studentId = await SeedUserAsync(db, UserRole.Student);
            lessonId = await SeedLessonAsync(db, isDeleted: true, deletedBy: adminId, createdAt: DateTime.UtcNow.AddMinutes(10));
        }

        var studentClient = _factory.CreateAuthenticatedClient(studentId, "student");
        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var restoreResp = await adminClient.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null);
        restoreResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var publishedPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=published&pageSize=100", TestJson.Options);

        var item = publishedPage!.Items.Single(i => i.Id == lessonId);
        item.IsDeleted.Should().BeFalse();
        item.Status.Should().Be("published");
        item.DeletedAt.Should().BeNull();
        item.DeletedBy.Should().BeNull();
    }

    [Fact]
    public async Task IdempotentRestore()
    {
        Guid adminId;
        Guid deletedLessonId;
        Guid activeLessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            deletedLessonId = await SeedLessonAsync(db, isDeleted: true, deletedBy: adminId);
            activeLessonId = await SeedLessonAsync(db, isDeleted: false, deletedBy: null);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{deletedLessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{deletedLessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Restoring an already active item is a no-op returning 204 with no new audit entry
        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{activeLessonId}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Unknown id returns 404
        (await adminClient.PostAsync($"/api/v1/admin/content/lesson/{Guid.NewGuid()}/restore", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_RESTORED"))
            .Should().Be(1);
    }

    [Fact]
    public async Task AuditWritten()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db, isDeleted: true, deletedBy: adminId);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PostAsync($"/api/v1/admin/content/lesson/{lessonId}/restore", null);
        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "CONTENT_RESTORED");
        audit.Details.Should().Contain("lesson").And.Contain(lessonId.ToString());
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e9_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E9 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SeedLessonAsync(
        CodeBacDbContext db,
        bool isDeleted,
        Guid? deletedBy,
        DateTime? createdAt = null)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E9 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E9 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس للاستعادة",
            TitleEn = $"E9 Lesson {Guid.NewGuid():N}",
            OrderIndex = 1,
            IsDeleted = isDeleted,
            DeletedAt = isDeleted ? DateTime.UtcNow : null,
            DeletedBy = deletedBy,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson.Id;
    }
}

