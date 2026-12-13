using FluentAssertions;

namespace CodeBac.IntegrationTests;

public class DemoDatabaseTests
{
    private const string SampleDemoAdo =
        "Host=ep-demo-prod.eu-central-1.aws.neon.tech;Port=5432;Database=neondb;Username=neondb_owner;Password=secret;SslMode=Require";

    private const string SampleDemoPoolerAdo =
        "Host=ep-demo-prod-pooler.eu-central-1.aws.neon.tech;Port=5432;Database=neondb;Username=neondb_owner;Password=secret;SslMode=Require";

    private const string SampleDemoUri =
        "postgresql://neondb_owner:secret@ep-demo-prod.eu-central-1.aws.neon.tech/neondb?sslmode=require";

    private const string SampleDemoPoolerUri =
        "postgresql://neondb_owner:secret@ep-demo-prod-pooler.eu-central-1.aws.neon.tech/neondb?sslmode=require";

    [Fact]
    public void ConnectionIsIsolated()
    {
        // 1. Missing or blank test connection must be rejected rather than falling back to Neon.
        Action missing = () => TestConfiguration.EnsureIsolatedTestConnection(null, SampleDemoAdo);
        missing.Should().Throw<InvalidOperationException>()
            .WithMessage("*CODEBAC_TEST_CONNECTION*");

        Action blank = () => TestConfiguration.EnsureIsolatedTestConnection("   ", SampleDemoAdo);
        blank.Should().Throw<InvalidOperationException>()
            .WithMessage("*CODEBAC_TEST_CONNECTION*");

        // 2. Identical host+port+database to demo DB must be rejected (ADO.NET, URI, and Neon -pooler vs unpooled).
        Action sameAdo = () => TestConfiguration.EnsureIsolatedTestConnection(SampleDemoAdo, SampleDemoAdo);
        sameAdo.Should().Throw<InvalidOperationException>()
            .WithMessage("*demo*");

        Action sameUriVsAdo = () => TestConfiguration.EnsureIsolatedTestConnection(SampleDemoUri, SampleDemoAdo);
        sameUriVsAdo.Should().Throw<InvalidOperationException>()
            .WithMessage("*demo*");

        Action unpooledTestVsPooledDemo = () =>
            TestConfiguration.EnsureIsolatedTestConnection(SampleDemoUri, SampleDemoPoolerAdo);
        unpooledTestVsPooledDemo.Should().Throw<InvalidOperationException>()
            .WithMessage("*demo*");

        Action pooledTestVsUnpooledDemo = () =>
            TestConfiguration.EnsureIsolatedTestConnection(SampleDemoPoolerUri, SampleDemoAdo);
        pooledTestVsUnpooledDemo.Should().Throw<InvalidOperationException>()
            .WithMessage("*demo*");

        Action omittedDbMatches = () =>
            TestConfiguration.EnsureIsolatedTestConnection(
                "Host=ep-demo-prod.eu-central-1.aws.neon.tech;Username=neondb_owner;Password=secret",
                SampleDemoAdo);
        omittedDbMatches.Should().Throw<InvalidOperationException>()
            .WithMessage("*demo*");

        // 3. Local isolated database and distinct Neon branch endpoints are permitted.
        const string localTest = "Host=localhost;Port=5432;Database=codebac_test;Username=postgres;Password=postgres";
        TestConfiguration.EnsureIsolatedTestConnection(localTest, SampleDemoAdo).Should().Be(localTest);

        const string isolatedNeonBranch =
            "Host=ep-isolated-test-branch.eu-central-1.aws.neon.tech;Port=5432;Database=neondb;Username=neondb_owner;Password=secret";
        TestConfiguration.EnsureIsolatedTestConnection(isolatedNeonBranch, SampleDemoAdo)
            .Should().Be(isolatedNeonBranch);

        // 4. If CODEBAC_TEST_CONNECTION is currently configured in the environment, verify it
        // does not collide with any configured Neon/demo connection string.
        var activeTestConn = Environment.GetEnvironmentVariable("CODEBAC_TEST_CONNECTION");
        if (!string.IsNullOrWhiteSpace(activeTestConn))
        {
            TestConfiguration.EnsureIsolatedTestConnection(activeTestConn)
                .Should().Be(activeTestConn);
        }
    }
}

