using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Admin;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AdminUserTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminUserTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RoleFilter()
    {
        Guid adminId;
        var token = $"e14rf_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, token, isActive: true);
            await SeedDomainUserAsync(db, UserRole.Student, token, isActive: true);
            await SeedDomainUserAsync(db, UserRole.Parent, token, isActive: true);
            await SeedDomainUserAsync(db, UserRole.Reviewer, token, isActive: false);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        foreach (var role in new[] { "student", "parent", "admin", "reviewer" })
        {
            var page = await adminClient.GetFromJsonAsync<PagedResult<AdminUserDto>>(
                $"/api/v1/admin/users?role={role.ToUpperInvariant()}&search={token}&pageSize=50", TestJson.Options);

            page.Should().NotBeNull();
            var match = page!.Items.Should().ContainSingle().Subject;
            match.Role.Should().Be(role);
            match.Status.Should().Be(role == "reviewer" ? "suspended" : "active");
        }
    }

    [Fact]
    public async Task RoleFilter_CombinedWithSearch()
    {
        Guid adminId;
        Guid targetStudentId;
        var token = $"e14combo_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, token);
            targetStudentId = await SeedDomainUserAsync(db, UserRole.Student, token);
            await SeedDomainUserAsync(db, UserRole.Parent, token);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var page = await adminClient.GetFromJsonAsync<PagedResult<AdminUserDto>>(
            $"/api/v1/admin/users?role=student&search={token}&pageSize=50", TestJson.Options);

        page!.Items.Should().ContainSingle(u => u.UserId == targetStudentId && u.Role == "student");
    }

    [Fact]
    public async Task UnknownRole_Returns400()
    {
        var adminClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), "admin");
        var resp = await adminClient.GetAsync("/api/v1/admin/users?role=superhero");
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Suspend_SetsInactive_AndAudits()
    {
        Guid adminId;
        Guid targetId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, $"e14susp_{Guid.NewGuid():N}");
            targetId = await SeedDomainUserAsync(db, UserRole.Student, $"e14susp_{Guid.NewGuid():N}");
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var cid = $"corr-susp-{Guid.NewGuid():N}";
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/users/{targetId}/suspend");
        req.Headers.Add("X-Correlation-Id", cid);

        var resp = await adminClient.SendAsync(req);
        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Unknown user -> 404
        (await adminClient.PostAsync($"/api/v1/admin/users/{Guid.NewGuid()}/suspend", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var target = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == targetId);
        target.IsActive.Should().BeFalse();

        var audit = await verifyDb.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "USER_SUSPENDED");
        audit.Details.Should().Contain(targetId.ToString()).And.Contain(cid);
    }

    [Fact]
    public async Task Ban_SetsInactive_AndAudits()
    {
        Guid adminId;
        Guid targetId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, $"e14ban_{Guid.NewGuid():N}");
            targetId = await SeedDomainUserAsync(db, UserRole.Student, $"e14ban_{Guid.NewGuid():N}");
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var cid = $"corr-ban-{Guid.NewGuid():N}";
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/users/{targetId}/ban");
        req.Headers.Add("X-Correlation-Id", cid);

        (await adminClient.SendAsync(req)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == targetId)).IsActive.Should().BeFalse();

        var audit = await verifyDb.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "USER_BANNED");
        audit.Details.Should().Contain(targetId.ToString()).And.Contain(cid);
    }

    [Fact]
    public async Task Reactivate_SetsActive_AndAudits()
    {
        Guid adminId;
        Guid targetId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, $"e14re_{Guid.NewGuid():N}");
            targetId = await SeedDomainUserAsync(db, UserRole.Student, $"e14re_{Guid.NewGuid():N}", isActive: false);
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var cid = $"corr-re-{Guid.NewGuid():N}";
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/users/{targetId}/reactivate");
        req.Headers.Add("X-Correlation-Id", cid);

        (await adminClient.SendAsync(req)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == targetId)).IsActive.Should().BeTrue();

        var audit = await verifyDb.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.UserId == adminId && a.Action == "USER_REACTIVATED");
        audit.Details.Should().Contain(targetId.ToString()).And.Contain(cid);
    }

    [Fact]
    public async Task SelfSuspend_Returns400()
    {
        Guid adminId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, $"e14self_{Guid.NewGuid():N}");
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");

        var selfSuspend = await adminClient.PostAsync($"/api/v1/admin/users/{adminId}/suspend", null);
        selfSuspend.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var doc = JsonDocument.Parse(await selfSuspend.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
        }

        var selfBan = await adminClient.PostAsync($"/api/v1/admin/users/{adminId}/ban", null);
        selfBan.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var doc2 = JsonDocument.Parse(await selfBan.Content.ReadAsStringAsync()))
        {
            doc2.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
        }
    }

    [Fact]
    public async Task SuspendedUser_LoginReturns403()
    {
        Guid adminId;
        Guid studentId;
        var email = $"e14login_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, $"e14log_{Guid.NewGuid():N}");

            var appUser = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                FullName = "Login Check Student",
                EmailConfirmed = true
            };
            (await userManager.CreateAsync(appUser, password)).Succeeded.Should().BeTrue();
            (await userManager.AddToRoleAsync(appUser, nameof(UserRole.Student))).Succeeded.Should().BeTrue();

            db.Users.Add(new User
            {
                Id = appUser.Id,
                FullName = appUser.FullName,
                Email = email,
                Role = UserRole.Student,
                EmailVerified = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            studentId = appUser.Id;
        }

        var anonClient = _factory.CreateClient();
        (await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        (await adminClient.PostAsync($"/api/v1/admin/users/{studentId}/suspend", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var suspendedLogin = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        suspendedLogin.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using (var doc = JsonDocument.Parse(await suspendedLogin.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AccountSuspended);
        }

        // Reactivate restores login
        (await adminClient.PostAsync($"/api/v1/admin/users/{studentId}/reactivate", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task LegacyStatusRoute_StillWorks()
    {
        Guid adminId;
        Guid targetId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await SeedDomainUserAsync(db, UserRole.Admin, $"e14leg_{Guid.NewGuid():N}");
            targetId = await SeedDomainUserAsync(db, UserRole.Student, $"e14leg_{Guid.NewGuid():N}");
        }

        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        (await adminClient.PatchAsJsonAsync($"/api/v1/admin/users/{targetId}/status", new { isActive = false }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var s1 = _factory.Services.CreateScope())
        {
            var db1 = s1.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            (await db1.Users.AsNoTracking().SingleAsync(u => u.Id == targetId)).IsActive.Should().BeFalse();
        }

        (await adminClient.PatchAsJsonAsync($"/api/v1/admin/users/{targetId}/status", new { isActive = true }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var s2 = _factory.Services.CreateScope();
        var db2 = s2.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        (await db2.Users.AsNoTracking().SingleAsync(u => u.Id == targetId)).IsActive.Should().BeTrue();
    }

    private static async Task<Guid> SeedDomainUserAsync(
        CodeBacDbContext db,
        UserRole role,
        string token,
        bool isActive = true)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = id,
            Email = $"{token}_{role}_{id:N}@codebac.test",
            Role = role,
            FullName = $"{token} {role}",
            EmailVerified = true,
            IsActive = isActive,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }
}

