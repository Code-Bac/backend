using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CodeBac.IntegrationTests;

public class SchemaArtifactTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SchemaArtifactTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MatchesCleanDatabase()
    {
        var repoRoot = FindRepoRoot();
        var artifactPath = Path.Combine(repoRoot, "artifacts", "codebac_final_schema.sql");
        File.Exists(artifactPath).Should().BeTrue("artifacts/codebac_final_schema.sql must exist");

        var sql = await File.ReadAllTextAsync(artifactPath);
        sql.Should().NotBeNullOrWhiteSpace();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var allMigrations = db.Database.GetMigrations().ToList();
        var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToList();

        db.Database.HasPendingModelChanges().Should().BeFalse("no EF Core model drift may remain");
        pendingMigrations.Should().BeEmpty("no unapplied migrations may exist");
        appliedMigrations.Should().BeEquivalentTo(allMigrations);

        foreach (var migrationId in allMigrations)
        {
            sql.Should().Contain(
                $"'{migrationId}'",
                $"artifacts/codebac_final_schema.sql must include migration '{migrationId}'");
        }

        // Apply the artifact SQL twice to an empty database on the same Postgres server
        // (proving both idempotency and exact schema equivalence with EF Core migrations).
        var baseConnString = db.Database.GetConnectionString();
        baseConnString.Should().NotBeNullOrWhiteSpace();

        var baseBuilder = new NpgsqlConnectionStringBuilder(baseConnString);
        var tempDbName = $"codebac_schema_check_{Guid.NewGuid():N}"[..40];

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnString)
        {
            Database = "postgres",
            Pooling = false
        };
        var tempBuilder = new NpgsqlConnectionStringBuilder(baseConnString)
        {
            Database = tempDbName,
            Pooling = false
        };

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{tempDbName}\";", adminConn);
            await createCmd.ExecuteNonQueryAsync();
        }

        try
        {
            await using (var tempConn = new NpgsqlConnection(tempBuilder.ConnectionString))
            {
                await tempConn.OpenAsync();

                // First application on a clean database
                await ExecuteSqlScriptAsync(tempConn, sql);

                // Second application proves the artifact is genuinely idempotent
                await ExecuteSqlScriptAsync(tempConn, sql);
            }

            var expectedSnapshot = await CaptureSchemaSnapshotAsync(baseBuilder.ConnectionString);
            var artifactSnapshot = await CaptureSchemaSnapshotAsync(tempBuilder.ConnectionString);

            artifactSnapshot.MigrationIds.Should().Equal(
                expectedSnapshot.MigrationIds,
                "__EFMigrationsHistory in the artifact database must match EF Core migrations");

            artifactSnapshot.Tables.Should().Equal(
                expectedSnapshot.Tables,
                "public tables created by the schema artifact must match a clean EF-migrated database");

            artifactSnapshot.Columns.Should().Equal(
                expectedSnapshot.Columns,
                "every column name, type, nullability, length, and precision must match");

            artifactSnapshot.Constraints.Should().Equal(
                expectedSnapshot.Constraints,
                "primary keys, unique constraints, foreign keys, and check constraints must match");

            artifactSnapshot.Indexes.Should().Equal(
                expectedSnapshot.Indexes,
                "every PostgreSQL index definition must match a clean EF-migrated database");

            artifactSnapshot.Extensions.Should().Equal(
                expectedSnapshot.Extensions,
                "installed PostgreSQL extensions must match a clean EF-migrated database");
        }
        finally
        {
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using var dropCmd = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{tempDbName}\" WITH (FORCE);", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }

        // Verify generation scripts and documented diff check exist.
        File.Exists(Path.Combine(repoRoot, "scripts", "generate-schema-artifact.sh"))
            .Should().BeTrue("POSIX schema generation script must exist");
        File.Exists(Path.Combine(repoRoot, "scripts", "generate-schema-artifact.ps1"))
            .Should().BeTrue("PowerShell schema generation script must exist");

        var deploymentDoc = await File.ReadAllTextAsync(Path.Combine(repoRoot, "DEPLOYMENT.md"));
        deploymentDoc.Should().Contain("generate-schema-artifact");
        deploymentDoc.Should().Contain("SchemaArtifactTests.MatchesCleanDatabase");
    }

    private static async Task ExecuteSqlScriptAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn)
        {
            CommandTimeout = 120
        };
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed record SchemaSnapshot(
        List<string> MigrationIds,
        List<string> Tables,
        List<string> Columns,
        List<string> Constraints,
        List<string> Indexes,
        List<string> Extensions);

    private static async Task<SchemaSnapshot> CaptureSchemaSnapshotAsync(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync();

        var migrations = await QueryStringsAsync(conn,
            """
            SELECT "MigrationId"
            FROM "__EFMigrationsHistory"
            ORDER BY "MigrationId";
            """);

        var tables = await QueryStringsAsync(conn,
            """
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public' AND table_type = 'BASE TABLE'
            ORDER BY table_name;
            """);

        var columns = await QueryStringsAsync(conn,
            """
            SELECT table_name || '|' || column_name || '|' || data_type || '|' || udt_name || '|' ||
                   is_nullable || '|' || COALESCE(character_maximum_length::text, '') || '|' ||
                   COALESCE(numeric_precision::text, '') || '|' || COALESCE(numeric_scale::text, '') || '|' ||
                   COALESCE(column_default, '') || '|' || is_identity || '|' || COALESCE(identity_generation, '')
            FROM information_schema.columns
            WHERE table_schema = 'public'
            ORDER BY table_name, column_name;
            """);

        var constraints = await QueryStringsAsync(conn,
            """
            SELECT c.relname::text || '|' || con.conname::text || '|' || con.contype::text || '|' || pg_get_constraintdef(con.oid)
            FROM pg_constraint con
            JOIN pg_class c ON c.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public'
            ORDER BY c.relname, con.conname;
            """);

        var indexes = await QueryStringsAsync(conn,
            """
            SELECT tablename || '|' || indexname || '|' || indexdef
            FROM pg_indexes
            WHERE schemaname = 'public'
            ORDER BY tablename, indexname;
            """);

        var extensions = await QueryStringsAsync(conn,
            """
            SELECT extname
            FROM pg_extension
            ORDER BY extname;
            """);

        return new SchemaSnapshot(migrations, tables, columns, constraints, indexes, extensions);
    }

    private static async Task<List<string>> QueryStringsAsync(NpgsqlConnection conn, string sql)
    {
        var results = new List<string>();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(reader.GetString(0));
        }
        return results;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CodeBac.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root (CodeBac.slnx).");
    }
}

