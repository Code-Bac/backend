using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodeBac.IntegrationTests;

public class AdminTransactionTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public AdminTransactionTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private sealed class FailOnReindexQueueCommandInterceptor : DbCommandInterceptor
    {
        public bool Triggered { get; private set; }

        private void CheckAndThrow(DbCommand command)
        {
            if (command.CommandText.Contains("\"CONTENT_REINDEX_QUEUE\"", StringComparison.Ordinal))
            {
                Triggered = true;
                throw new InvalidOperationException("Injected mid-transaction DB failure on CONTENT_REINDEX_QUEUE.");
            }
        }

        public override DbDataReader ReaderExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result)
        {
            CheckAndThrow(command);
            return base.ReaderExecuted(command, eventData, result);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            CheckAndThrow(command);
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override int NonQueryExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result)
        {
            CheckAndThrow(command);
            return base.NonQueryExecuted(command, eventData, result);
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            CheckAndThrow(command);
            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Rollback_LeavesNoPartialRows()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e15rb");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e15rb");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var token = $"e15rb_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var interceptor = new FailOnReindexQueueCommandInterceptor();
        var isolatedConn = TestConfiguration.EnsureIsolatedTestConnection(
            Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION"));

        using var failingFactory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<CodeBacDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.AddDbContext<CodeBacDbContext>(options =>
                    options.UseNpgsql(isolatedConn, npgsql =>
                            npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName))
                        .AddInterceptors(interceptor));
            }));

        var failingReviewerClient = failingFactory.CreateClient();
        failingReviewerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        failingReviewerClient.DefaultRequestHeaders.Add("X-Test-User-Id", reviewerId.ToString());
        failingReviewerClient.DefaultRequestHeaders.Add("X-Test-Role", "reviewer");
        var approveResp = await failingReviewerClient.PostAsJsonAsync(
            $"/api/v1/review/revisions/{rev!.RevisionId}/approve",
            new { comments = "Must roll back" });

        approveResp.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        interceptor.Triggered.Should().BeTrue("mid-transaction failure must fire after SQL statements execute in the transaction");

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        (await verifyDb.Lessons.IgnoreQueryFilters().AsNoTracking()
                .CountAsync(l => l.UnitId == prereqs.UnitId && l.TitleEn == $"Lesson {token}"))
            .Should().Be(0, "rolled-back approval must not leave a live entity row");

        var persistedRev = await verifyDb.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == rev.RevisionId);
        persistedRev.Status.Should().Be(RevisionStatus.PendingReview);
        persistedRev.EntityId.Should().BeNull();

        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == rev.RevisionId))
            .Should().Be(0);
        (await verifyDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == rev.RevisionId))
            .Should().Be(0);
        (await verifyDb.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == reviewerId && a.Details!.Contains(rev.RevisionId.ToString())))
            .Should().Be(0);
    }

    [Fact]
    public async Task ConcurrentApprove_OneWinner()
    {
        Guid adminId;
        Guid reviewerId;
        ContentTypeTestMatrix.Prerequisites prereqs;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            adminId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Admin, "e15conc");
            reviewerId = await ContentTypeTestMatrix.SeedUserAsync(db, UserRole.Reviewer, "e15conc");
            prereqs = await ContentTypeTestMatrix.SeedPrerequisitesAsync(db);
        }

        var token = $"e15conc_{Guid.NewGuid():N}";
        var adminClient = _factory.CreateAuthenticatedClient(adminId, "admin");
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/admin/content/lesson",
            ContentTypeTestMatrix.BuildCreatePayload("lesson", prereqs, token));
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var rev = await createResp.Content.ReadFromJsonAsync<RevisionSummaryDto>(TestJson.Options);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(async i =>
        {
            using var client = _factory.CreateAuthenticatedClient(reviewerId, "reviewer");
            return await client.PostAsJsonAsync(
                $"/api/v1/review/revisions/{rev!.RevisionId}/approve",
                new { comments = $"Concurrent approve {i}" });
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.NoContent).Should().Be(1);
        var conflicts = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        conflicts.Should().HaveCount(4);

        foreach (var conflict in conflicts)
        {
            using var doc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.RevisionNotPending);
        }

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        (await verifyDb.Lessons.AsNoTracking()
                .CountAsync(l => l.UnitId == prereqs.UnitId && l.TitleEn == $"Lesson {token}"))
            .Should().Be(1);
        (await verifyDb.ContentReviews.AsNoTracking().CountAsync(rv => rv.RevisionId == rev!.RevisionId))
            .Should().Be(1);
        (await verifyDb.ContentReindexQueue.AsNoTracking().CountAsync(q => q.RevisionId == rev!.RevisionId))
            .Should().Be(1);
        (await verifyDb.AuditLogs.AsNoTracking().CountAsync(a =>
                a.UserId == reviewerId && a.Action == "REVISION_APPROVED" && a.Details!.Contains(rev!.RevisionId.ToString())))
            .Should().Be(1);
    }
}

