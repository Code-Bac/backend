using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AdminContentCreateTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminContentCreateTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NoLiveRowBeforeApproval()
    {
        Guid adminId;
        Guid unitId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, unitId) = await SeedSubjectUnitAsync(db);
        }

        var token = $"e6new_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
        {
            unitId,
            titleAr = $"درس جديد {token}",
            titleEn = $"New Lesson {token}",
            orderIndex = 1
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.EntityType.Should().Be("lesson");
        dto.EntityId.Should().BeNull();
        dto.Status.Should().Be("PendingReview");
        dto.AuthorId.Should().Be(adminId);
        dto.RevisionNumber.Should().Be(1);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var liveCount = await verifyDb.Lessons
            .IgnoreQueryFilters()
            .CountAsync(l => l.UnitId == unitId && l.TitleEn == $"New Lesson {token}");
        liveCount.Should().Be(0);

        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "CONTENT_REVISION_CREATED");
        audit.Details.Should().Contain(dto.RevisionId.ToString());
    }

    [Fact]
    public async Task NullContentId_IsPersisted()
    {
        Guid adminId;
        Guid unitId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            (_, unitId) = await SeedSubjectUnitAsync(db);
        }

        var token = $"e6draft_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var resp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lessons?draft=true", new
        {
            snapshot = new
            {
                unitId,
                titleAr = $"مسودة {token}",
                titleEn = $"Draft {token}"
            }
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await resp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);
        dto.Should().NotBeNull();
        dto!.EntityType.Should().Be("lesson");
        dto.EntityId.Should().BeNull();
        dto.Status.Should().Be("Draft");

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var rev = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == dto.RevisionId);
        rev.EntityId.Should().BeNull();
        rev.EntityType.Should().Be("lesson");
        rev.Status.Should().Be(RevisionStatus.Draft);
        rev.RevisionNumber.Should().Be(1);

        using var doc = JsonDocument.Parse(rev.ContentSnapshot);
        doc.RootElement.GetProperty("titleEn").GetString().Should().Be($"Draft {token}");
    }

    [Fact]
    public async Task ValidationFailure_NoRevision()
    {
        Guid adminId;
        Guid reviewerId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedUserAsync(db, UserRole.Admin);
            reviewerId = await SeedUserAsync(db, UserRole.Reviewer);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        // Missing required fields for lesson create
        var badSnapshotResp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
        {
            titleEn = "Missing unitId and titleAr"
        });
        badSnapshotResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Unsupported type
        var badTypeResp = await adminClient.PostAsJsonAsync("/api/v1/admin/content/unknown-type", new
        {
            title = "Anything"
        });
        badTypeResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Reviewer role cannot create content
        var reviewerClient = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
        var forbiddenResp = await reviewerClient.PostAsJsonAsync("/api/v1/admin/content/lesson", new
        {
            titleEn = "Forbidden"
        });
        forbiddenResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.ContentRevisions.CountAsync(r => r.AuthorId == adminId || r.AuthorId == reviewerId)).Should().Be(0);
        (await verifyDb.AuditLogs.CountAsync(a => a.UserId == adminId || a.UserId == reviewerId)).Should().Be(0);
    }

    private static async Task<Guid> SeedUserAsync(CodeBacDbContext db, UserRole role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"e6_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"E6 {role} {id:N}",
            IsActive = true,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<(Guid SubjectId, Guid UnitId)> SeedSubjectUnitAsync(CodeBacDbContext db)
    {
        var subject = new Subject { Id = Guid.NewGuid(), TitleAr = "مادة", TitleEn = $"E6 Sub {Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow };
        var unit = new Unit { Id = Guid.NewGuid(), SubjectId = subject.Id, TitleAr = "وحدة", TitleEn = "E6 Unit", OrderIndex = 1, CreatedAt = DateTime.UtcNow };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        await db.SaveChangesAsync();
        return (subject.Id, unit.Id);
    }
}

