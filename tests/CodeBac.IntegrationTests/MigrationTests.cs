using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit.Abstractions;

namespace CodeBac.IntegrationTests;

public class MigrationTests
{
    private const string PreRenameMigrationId = "20261214000523_AddSoftDelete";

    private readonly ITestOutputHelper _output;

    public MigrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Rename_PreservesData()
    {
        var explicitConn = Environment.GetEnvironmentVariable("CODEBAC_MIGRATION_TEST_CONNECTION");
        var sharedTestConn = Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION");
        var baseConnection = !string.IsNullOrWhiteSpace(explicitConn) ? explicitConn : sharedTestConn;

        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            _output.WriteLine("Skipping Rename_PreservesData because neither CODEBAC_MIGRATION_TEST_CONNECTION nor CODEBAC_TEST_CONNECTION is set.");
            return;
        }

        var csb = new NpgsqlConnectionStringBuilder(TestConfiguration.EnsureIsolatedTestConnection(baseConnection));
        if (string.IsNullOrWhiteSpace(explicitConn) &&
            csb.Host?.Contains("neon.tech", StringComparison.OrdinalIgnoreCase) == true)
        {
            _output.WriteLine("Skipping Rename_PreservesData on Neon without explicit CODEBAC_MIGRATION_TEST_CONNECTION.");
            return;
        }

        csb.Database = $"codebac_rename_test_{Guid.NewGuid():N}";

        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql(
                csb.ConnectionString,
                npgsql => npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName))
            .Options;

        await using var db = new CodeBacDbContext(options);
        try
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync(PreRenameMigrationId);

            var userId = Guid.NewGuid();
            var subjectId = Guid.NewGuid();
            var unitId = Guid.NewGuid();
            var lessonId = Guid.NewGuid();
            var resourceId = Guid.NewGuid();
            var revisionId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""USERS"" (user_id, email, full_name, role, is_active, email_verified, created_at)
                VALUES ({userId}, {$"mig_{userId:N}@codebac.org"}, 'Mig User', 'Admin', true, true, {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""SUBJECTS"" (subject_id, title_ar, title_en, is_deleted, created_at)
                VALUES ({subjectId}, 'مادة', 'Mig Subject', false, {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""UNITS"" (unit_id, subject_id, title_ar, title_en, order_index, is_deleted, created_at)
                VALUES ({unitId}, {subjectId}, 'وحدة', 'Mig Unit', 1, false, {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""LESSONS"" (lesson_id, unit_id, title_ar, title_en, order_index, is_deleted, created_at)
                VALUES ({lessonId}, {unitId}, 'درس', 'Mig Lesson', 1, false, {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""LEARNING_RESOURCES"" (resource_id, lesson_id, resource_type, url, caption, is_deleted, created_at)
                VALUES ({resourceId}, {lessonId}, 'video', 'https://example.com/v.mp4', 'Preserved Resource Title', false, {now});");

            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""CONTENT_REVISIONS"" (revision_id, entity_type, entity_id, content_snapshot, author_id, status, created_at)
                VALUES ({revisionId}, 'lesson', {lessonId}, '{{""titleEn"":""Preserved""}}', {userId}, 'PendingReview', {now});");

            // Migrate to latest (AlignResourceAndRevisionColumns).
            await migrator.MigrateAsync();

            var resourceColumns = await db.Database
                .SqlQueryRaw<string>(@"SELECT column_name FROM information_schema.columns WHERE table_name = 'LEARNING_RESOURCES'")
                .ToListAsync();
            resourceColumns.Should().Contain("title").And.NotContain("caption");

            var revisionColumns = await db.Database
                .SqlQueryRaw<string>(@"SELECT column_name FROM information_schema.columns WHERE table_name = 'CONTENT_REVISIONS'")
                .ToListAsync();
            revisionColumns.Should().Contain(["content_type", "content_data", "created_by", "revision_number"])
                .And.NotContain(["entity_type", "content_snapshot", "author_id"]);

            var resource = await db.LearningResources.AsNoTracking().SingleAsync(r => r.Id == resourceId);
            resource.Title.Should().Be("Preserved Resource Title");

            var revision = await db.ContentRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId);
            revision.EntityType.Should().Be("lesson");
            revision.EntityId.Should().Be(lessonId);
            revision.ContentSnapshot.Should().Be("{\"titleEn\":\"Preserved\"}");
            revision.AuthorId.Should().Be(userId);
            revision.RevisionNumber.Should().Be(1);
            revision.Status.Should().Be(RevisionStatus.PendingReview);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
