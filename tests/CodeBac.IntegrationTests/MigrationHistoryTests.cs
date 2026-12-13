using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit.Abstractions;

namespace CodeBac.IntegrationTests;

public class MigrationHistoryTests
{
    private const string CanonicalMigrationsNamespace = "CodeBac.Infrastructure.Migrations";

    private readonly ITestOutputHelper _output;

    public MigrationHistoryTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void SingleSnapshotExists_AndAllMigrationsLiveInCanonicalNamespace()
    {
        var infraAssembly = typeof(CodeBacDbContext).Assembly;

        var snapshots = infraAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ModelSnapshot).IsAssignableFrom(t))
            .ToList();

        snapshots.Should().ContainSingle("there must be exactly one EF Core ModelSnapshot in CodeBac.Infrastructure");
        snapshots[0].Namespace.Should().Be(CanonicalMigrationsNamespace);

        var migrations = infraAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(Migration).IsAssignableFrom(t))
            .ToList();

        migrations.Should().NotBeEmpty();
        migrations.Should().AllSatisfy(m =>
            m.Namespace.Should().Be(
                CanonicalMigrationsNamespace,
                $"migration '{m.Name}' must reside in the canonical '{CanonicalMigrationsNamespace}' namespace"));
    }

    [Fact]
    public void NoPendingModelChanges()
    {
        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=codebac_model_check;Username=postgres;Password=postgres",
                npgsql => npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName))
            .Options;

        using var context = new CodeBacDbContext(options);

        context.Database.HasPendingModelChanges().Should().BeFalse(
            "all domain and configuration changes must be captured in a consolidated migration");
    }

    [Fact]
    public async Task CleanDatabase_AppliesAllMigrations()
    {
        var explicitConn = Environment.GetEnvironmentVariable("CODEBAC_MIGRATION_TEST_CONNECTION");
        var sharedTestConn = Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION");
        var baseConnection = !string.IsNullOrWhiteSpace(explicitConn) ? explicitConn : sharedTestConn;

        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            _output.WriteLine("Skipping CleanDatabase_AppliesAllMigrations because neither CODEBAC_MIGRATION_TEST_CONNECTION nor CODEBAC_TEST_CONNECTION is set.");
            return;
        }

        var csb = new NpgsqlConnectionStringBuilder(TestConfiguration.EnsureIsolatedTestConnection(baseConnection));
        if (string.IsNullOrWhiteSpace(explicitConn) &&
            csb.Host?.Contains("neon.tech", StringComparison.OrdinalIgnoreCase) == true)
        {
            _output.WriteLine("Skipping CleanDatabase_AppliesAllMigrations on Neon without explicit CODEBAC_MIGRATION_TEST_CONNECTION.");
            return;
        }

        // Always target a unique ephemeral database so parallel integration tests
        // sharing CODEBAC_TEST_CONNECTION are never disrupted or dropped.
        csb.Database = $"codebac_mig_test_{Guid.NewGuid():N}";

        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql(
                csb.ConnectionString,
                npgsql => npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName))
            .Options;

        await using var context = new CodeBacDbContext(options);
        try
        {
            await context.Database.MigrateAsync();

            var pending = await context.Database.GetPendingMigrationsAsync();
            pending.Should().BeEmpty();
            context.Database.HasPendingModelChanges().Should().BeFalse();
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }
}

