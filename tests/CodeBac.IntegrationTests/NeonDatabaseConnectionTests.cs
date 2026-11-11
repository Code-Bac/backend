using System.Data.Common;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;
using Xunit.Abstractions;

namespace CodeBac.IntegrationTests;

public class NeonDatabaseConnectionTests
{
    private readonly ITestOutputHelper _output;
    private readonly string _connectionString;

    public NeonDatabaseConnectionTests(ITestOutputHelper output)
    {
        _output = output;

        var dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !File.Exists(Path.Combine(dir, "src", "CodeBac.WebApi", "appsettings.json")))
        {
            var parent = Directory.GetParent(dir);
            if (parent == null) break;
            dir = parent.FullName;
        }

        var appSettingsPath = Path.Combine(dir, "src", "CodeBac.WebApi");
        var config = new ConfigurationBuilder()
            .SetBasePath(appSettingsPath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Local.json", optional: true)
            .AddUserSecrets<CodeBac.WebApi.Controllers.HealthController>(optional: true)
            .AddEnvironmentVariables()
            .Build();

        _connectionString = config.GetConnectionString("Neon")
            ?? config.GetConnectionString("DefaultConnection")
            ?? string.Empty;
    }

    [Fact]
    public async Task NeonPostgres_CanConnectAndHasAll37Tables()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            _output.WriteLine("Skipping NeonDatabaseConnectionTests because no connection string was configured.");
            return;
        }

        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql(_connectionString)
            .Options;

        await using var context = new CodeBacDbContext(options);

        // 1. Test connection
        var canConnect = await context.Database.CanConnectAsync();
        canConnect.Should().BeTrue("should successfully connect to Neon PostgreSQL");

        // 2. Query table names in public schema
        var tableNames = new List<string>();
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name;";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tableNames.Add(reader.GetString(0));
            }
        }

        _output.WriteLine($"Total public tables found in Neon: {tableNames.Count}");
        foreach (var t in tableNames)
        {
            _output.WriteLine($"  - {t}");
        }

        // Verify key tables exist
        tableNames.Should().Contain(new[]
        {
            "USERS",
            "STUDENT_PROFILES",
            "PARENT_LINKING_CODES",
            "PARENT_STUDENT_RELATIONSHIPS",
            "SUBJECTS",
            "UNITS",
            "LESSONS",
            "LEARNING_RESOURCES",
            "GLOSSARY_TERMS",
            "LESSON_GLOSSARY_TERMS",
            "SUMMARIES",
            "EXERCISES",
            "EXERCISE_TEST_CASES",
            "HINTS",
            "EXERCISE_SUBMISSIONS",
            "QUESTIONS",
            "ANSWER_OPTIONS",
            "QUIZZES",
            "QUIZ_QUESTIONS",
            "QUIZ_ATTEMPTS",
            "QUIZ_ANSWERS",
            "MOCK_EXAMS",
            "MOCK_EXAM_QUESTIONS",
            "MOCK_EXAM_ATTEMPTS",
            "MOCK_EXAM_ANSWERS",
            "PROGRESS",
            "LEARNING_RECOMMENDATIONS",
            "BADGES",
            "STUDENT_BADGES",
            "POINTS_TRANSACTIONS",
            "STREAKS",
            "COMMUNITY_POSTS",
            "COMMUNITY_ANSWERS",
            "AI_INTERACTIONS",
            "CONTENT_REVISIONS",
            "CONTENT_REVIEWS",
            "AUDIT_LOGS",
            "REFRESH_TOKENS",
            "AspNetUsers",
            "AspNetRoles"
        });
    }

    [Fact]
    public async Task NeonPostgres_CheckForDuplicatesBeforeIndexMigration()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            _output.WriteLine("Skipping Neon duplicate check because connection string is not set.");
            return;
        }

        var options = new DbContextOptionsBuilder<CodeBacDbContext>()
            .UseNpgsql(_connectionString)
            .Options;

        await using var context = new CodeBacDbContext(options);
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();

        // 1. REFRESH_TOKENS duplicate check
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = @"SELECT token_hash, COUNT(*) FROM ""REFRESH_TOKENS"" GROUP BY token_hash HAVING COUNT(*) > 1;";
            await using var reader = await cmd.ExecuteReaderAsync();
            var duplicates = new List<string>();
            while (await reader.ReadAsync())
            {
                duplicates.Add($"{reader.GetString(0)}: {reader.GetInt64(1)}");
            }
            _output.WriteLine($"REFRESH_TOKENS duplicates count: {duplicates.Count}");
            foreach (var d in duplicates) _output.WriteLine($"  Duplicate: {d}");
            duplicates.Should().BeEmpty("REFRESH_TOKENS must have zero duplicate token_hash rows");
        }

        // 2. PROGRESS duplicate check
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = @"SELECT student_id, lesson_id, COUNT(*) FROM ""PROGRESS"" GROUP BY student_id, lesson_id HAVING COUNT(*) > 1;";
            await using var reader = await cmd.ExecuteReaderAsync();
            var duplicates = new List<string>();
            while (await reader.ReadAsync())
            {
                duplicates.Add($"{reader.GetGuid(0)}, {reader.GetGuid(1)}: {reader.GetInt64(2)}");
            }
            _output.WriteLine($"PROGRESS duplicates count: {duplicates.Count}");
            foreach (var d in duplicates) _output.WriteLine($"  Duplicate: {d}");
            duplicates.Should().BeEmpty("PROGRESS must have zero duplicate (student_id, lesson_id) rows");
        }
    }
}
