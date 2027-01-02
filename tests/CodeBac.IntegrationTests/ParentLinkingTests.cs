using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ParentLinkingTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ParentLinkingTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private sealed class TestClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nxt) =>
            {
                if (ctx.Request.Headers.TryGetValue("X-Test-Client-Ip", out var ipHeader) &&
                    IPAddress.TryParse(ipHeader.FirstOrDefault(), out var ip))
                {
                    ctx.Connection.RemoteIpAddress = ip;
                }
                await nxt();
            });
            next(app);
        };
    }

    private WebApplicationFactory<Program> CreateIsolatedFactory() =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
            });
        });

    private static HttpClient CreateClient(
        WebApplicationFactory<Program> app,
        Guid userId,
        string role,
        string clientIp = "10.0.0.1")
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        client.DefaultRequestHeaders.Add("X-Test-Client-Ip", clientIp);
        return client;
    }

    private static async Task<Guid> SeedStudentAsync(CodeBacDbContext db, string? initialCode = null)
    {
        var studentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = studentId,
            Email = $"b7_student_{studentId:N}@codebac.org",
            Role = UserRole.Student,
            FullName = $"B7 Student {studentId:N}"[..24],
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = studentId,
            TotalPoints = 0,
            LeaderboardOptIn = true,
            CreatedAt = DateTime.UtcNow
        });

        if (initialCode is not null)
        {
            db.ParentLinkingCodes.Add(new ParentLinkingCode
            {
                Id = Guid.NewGuid(),
                StudentId = studentId,
                Code = initialCode,
                IsUsed = false,
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        return studentId;
    }

    private static async Task<Guid> SeedParentAsync(CodeBacDbContext db)
    {
        var parentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = parentId,
            Email = $"b7_parent_{parentId:N}@codebac.org",
            Role = UserRole.Parent,
            FullName = "B7 Parent",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return parentId;
    }

    [Fact]
    public async Task SecondUse_Fails()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db, "SINGLE01");
        var parent1 = await SeedParentAsync(db);
        var parent2 = await SeedParentAsync(db);

        var p1Client = CreateClient(app, parent1, "parent", "10.1.0.1");
        var p2Client = CreateClient(app, parent2, "parent", "10.1.0.2");

        var first = await p1Client.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "SINGLE01" });
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await p2Client.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "SINGLE01" });
        second.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await second.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.InvalidLinkingCode);

        var rels = await db.ParentStudentRelationships.AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .ToListAsync();
        rels.Should().ContainSingle();
        rels[0].ParentId.Should().Be(parent1);
    }

    [Fact]
    public async Task SecondParent_FailsCleanly()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db, "FIRSTP01");
        var parent1 = await SeedParentAsync(db);
        var parent2 = await SeedParentAsync(db);

        var p1Client = CreateClient(app, parent1, "parent", "10.1.0.3");
        (await p1Client.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "FIRSTP01" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Student generates a fresh unused code, then a second parent attempts to link the same student
        var studentClient = CreateClient(app, studentId, "student", "10.1.0.4");
        var codeDto = await studentClient.GetFromJsonAsync<LinkingCodeDto>("/api/v1/users/me/linking-code", TestJson.Options);
        codeDto.Should().NotBeNull();

        var p2Client = CreateClient(app, parent2, "parent", "10.1.0.5");
        var secondParentResp = await p2Client.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = codeDto!.Code });
        secondParentResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var rel = await db.ParentStudentRelationships.AsNoTracking()
            .SingleAsync(r => r.StudentId == studentId);
        rel.ParentId.Should().Be(parent1);
    }

    [Fact]
    public async Task ParentCanLinkTwoStudents()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var student1 = await SeedStudentAsync(db, "TWINS001");
        var student2 = await SeedStudentAsync(db, "TWINS002");
        var parentId = await SeedParentAsync(db);

        var parentClient = CreateClient(app, parentId, "parent", "10.1.0.6");
        (await parentClient.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "TWINS001" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await parentClient.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "TWINS002" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var listResp = await parentClient.GetAsync("/api/v1/parent/students");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await listResp.Content.ReadAsStringAsync());
        var ids = doc.RootElement.EnumerateArray().Select(e => e.GetProperty("studentId").GetGuid()).ToList();
        ids.Should().BeEquivalentTo([student1, student2]);
    }

    [Fact]
    public async Task InvalidCode_ReturnsErrorCode()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var parentId = await SeedParentAsync(db);
        var parentClient = CreateClient(app, parentId, "parent", "10.1.0.7");

        var resp = await parentClient.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "DOESNOT1" });
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain(ErrorCodes.InvalidLinkingCode);
    }

    [Fact]
    public async Task OldCode_StillLinks()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db);
        var parentId = await SeedParentAsync(db);

        // Old unused code (e.g. 180 days old) with no expiry remains valid (§9.9)
        db.ParentLinkingCodes.Add(new ParentLinkingCode
        {
            Id = Guid.NewGuid(),
            StudentId = studentId,
            Code = "OLDCD180",
            IsUsed = false,
            CreatedAt = DateTime.UtcNow.AddDays(-180)
        });
        await db.SaveChangesAsync();

        var parentClient = CreateClient(app, parentId, "parent", "10.1.0.8");
        var resp = await parentClient.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "OLDCD180" });
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var rel = await db.ParentStudentRelationships.AsNoTracking()
            .FirstOrDefaultAsync(r => r.StudentId == studentId && r.ParentId == parentId);
        rel.Should().NotBeNull();
    }

    [Fact]
    public async Task Regenerate_RevokesPriorCode()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var studentId = await SeedStudentAsync(db, "PRIOR001");
        var parentId = await SeedParentAsync(db);

        var studentClient = CreateClient(app, studentId, "student", "10.1.0.9");
        var regenResp = await studentClient.PostAsync("/api/v1/users/me/linking-code/regenerate", null);
        regenResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var newDto = await regenResp.Content.ReadFromJsonAsync<LinkingCodeDto>(TestJson.Options);
        newDto.Should().NotBeNull();
        newDto!.Code.Should().NotBe("PRIOR001");
        newDto.Code.Should().HaveLength(10);
        newDto.IsUsed.Should().BeFalse();

        // Prior code fails
        var parentClient = CreateClient(app, parentId, "parent", "10.1.0.10");
        var oldResp = await parentClient.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "PRIOR001" });
        oldResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await oldResp.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.InvalidLinkingCode);

        // New regenerated code succeeds
        var newResp = await parentClient.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = newDto.Code });
        newResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TooManyAttempts_Returns429()
    {
        await using var app = CreateIsolatedFactory();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var parent1 = await SeedParentAsync(db);
        var parent2 = await SeedParentAsync(db);

        var p1SameIp = CreateClient(app, parent1, "parent", "10.1.0.50");
        for (var i = 0; i < 5; i++)
        {
            var attempt = await p1SameIp.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = $"WRONG00{i}" });
            attempt.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // 6th attempt from same parent + same IP -> 429 with Retry-After header
        var sixth = await p1SameIp.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "WRONG006" });
        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        sixth.Headers.TryGetValues("Retry-After", out var retryValues).Should().BeTrue();
        int.Parse(retryValues!.Single()).Should().BeGreaterThan(0);

        // Switching IP still blocked because per-parent-account limit is exhausted
        var p1OtherIp = CreateClient(app, parent1, "parent", "10.1.0.51");
        (await p1OtherIp.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "WRONG007" }))
            .StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        // Another parent on the same IP is also blocked because per-IP limit is exhausted
        var p2SameIp = CreateClient(app, parent2, "parent", "10.1.0.50");
        (await p2SameIp.PostAsJsonAsync("/api/v1/parent/link", new { linkingCode = "WRONG008" }))
            .StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }
}

