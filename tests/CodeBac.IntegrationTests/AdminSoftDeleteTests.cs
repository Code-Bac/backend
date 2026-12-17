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

public class AdminSoftDeleteTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminSoftDeleteTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HiddenFromStudents()
    {
        Guid adminId;
        Guid studentId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            studentId = await SeedUserAsync(db, UserRole.Student);
            lessonId = await SeedLessonAsync(db);
        }

        var studentClient = _factory.CreateAuthenticatedClient(studentId, "student");
        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await studentClient.GetAsync($"/api/v1/lessons/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task VisibleToAdmin()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db, DateTime.UtcNow.AddMinutes(10));
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var deletedPage = await adminClient.GetFromJsonAsync<PagedResult<AdminContentItemDto>>(
            "/api/v1/admin/content/lesson?status=deleted&pageSize=100", TestJson.Options);

        var item = deletedPage!.Items.Single(i => i.Id == lessonId);
        item.IsDeleted.Should().BeTrue();
        item.Status.Should().Be("deleted");
        item.DeletedAt.Should().NotBeNull();
        item.DeletedBy.Should().Be(adminId);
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
            lessonId = await SeedLessonAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var delResp = await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}");
        delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "CONTENT_SOFT_DELETED");
        audit.Details.Should().Contain("lesson").And.Contain(lessonId.ToString());
    }

    [Fact]
    public async Task Idempotent()
    {
        Guid adminId;
        Guid lessonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            lessonId = await SeedLessonAsync(db);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        DateTime firstDeletedAt;
        using (var scope1 = _factory.Services.CreateScope())
        {
            var db1 = scope1.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var deleted = await db1.Lessons.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == lessonId);
            deleted.IsDeleted.Should().BeTrue();
            firstDeletedAt = deleted.DeletedAt!.Value;
        }

        await Task.Delay(50);

        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{lessonId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope2 = _factory.Services.CreateScope())
        {
            var db2 = scope2.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var afterSecond = await db2.Lessons.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == lessonId);
            afterSecond.DeletedAt.Should().Be(firstDeletedAt);
            afterSecond.DeletedBy.Should().Be(adminId);

            (await db2.AuditLogs.CountAsync(a => a.UserId == adminId && a.Action == "CONTENT_SOFT_DELETED"))
                .Should().Be(1);
        }

        // Unknown id returns 404
        (await adminClient.DeleteAsync($"/api/v1/admin/content/lesson/{Guid.NewGuid()}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e8_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E8 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SeedLessonAsync(CodeBacDbContext db, DateTime? createdAt = null)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E8 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E8 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = "درس للحذف",
            TitleEn = $"E8 Lesson {Guid.NewGuid():N}",
            OrderIndex = 1,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson.Id;
    }
}

