using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodeBac.IntegrationTests;

public class ProblemDetailsContractTests : IClassFixture<TestWebApplicationFactory>, IClassFixture<CustomWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly CustomWebApplicationFactory _authFactory;

    public ProblemDetailsContractTests(TestWebApplicationFactory factory, CustomWebApplicationFactory authFactory)
    {
        _factory = factory;
        _authFactory = authFactory;
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(422)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task AllErrorStatusCodes_ReturnStandardizedProblemDetailsEnvelope(int expectedStatus)
    {
        var response = await TriggerStatusAsync(expectedStatus);

        ((int)response.StatusCode).Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        root.GetProperty("type").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("status").GetInt32().Should().Be(expectedStatus);
        root.GetProperty("code").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("detail").GetString().Should().NotBeNullOrWhiteSpace();
        root.TryGetProperty("errors", out var errors).Should().BeTrue();
        errors.ValueKind.Should().Be(JsonValueKind.Object);

        var bodyCorrelationId = root.GetProperty("correlationId").GetString();
        bodyCorrelationId.Should().NotBeNullOrWhiteSpace();
        response.Headers.TryGetValues("X-Correlation-Id", out var headerValues).Should().BeTrue();
        headerValues!.Single().Should().Be(bodyCorrelationId);

        if (expectedStatus == 500)
        {
            body.Should().NotContain("INTERNAL_SECRET_DIAGNOSTIC");
            body.Should().NotContain("StackTrace");
        }
    }

    [Fact]
    public async Task AuthEndpoints_DoNotReturnAdHocAnonymousErrorBodies()
    {
        var client = _factory.CreateClient();

        // Invalid parent linking code -> ProblemDetails envelope (no { message = ... })
        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register/parent", new
        {
            fullName = "Parent Test",
            email = $"adhoc_{Guid.NewGuid():N}@codebac.test",
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!",
            linkingCode = "NO-SUCH-CODE"
        });
        regResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        regResp.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var regJson = JsonDocument.Parse(await regResp.Content.ReadAsStringAsync());
        regJson.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.InvalidLinkingCode);

        // Confirm email unknown user -> ProblemDetails envelope (no { error = ... })
        var confirmResp = await client.GetAsync($"/api/v1/auth/confirm-email?userId={Guid.NewGuid()}&token=bad");
        confirmResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        confirmResp.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var confirmJson = JsonDocument.Parse(await confirmResp.Content.ReadAsStringAsync());
        confirmJson.RootElement.GetProperty("code").GetString().Should().NotBeNullOrWhiteSpace();

        // Invalid login credentials -> ProblemDetails envelope (no { message = ... })
        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = $"nobody_{Guid.NewGuid():N}@codebac.test",
            password = "WrongPassword123!"
        });
        loginResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        loginResp.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var loginJson = JsonDocument.Parse(await loginResp.Content.ReadAsStringAsync());
        loginJson.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.InvalidCredentials);
    }

    private async Task<HttpResponseMessage> TriggerStatusAsync(int status)
    {
        switch (status)
        {
            case 400:
            {
                var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());
                return await client.GetAsync("/api/v1/glossary?page=0&pageSize=10");
            }
            case 401:
            {
                var client = _authFactory.CreateClient();
                return await client.GetAsync("/api/v1/subjects");
            }
            case 403:
            {
                var studentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "student");
                return await studentClient.GetAsync("/api/v1/admin/users");
            }
            case 404:
            {
                var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());
                return await client.GetAsync($"/api/v1/lessons/{Guid.NewGuid()}");
            }
            case 409:
            {
                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
                var reviewerId = Guid.NewGuid();
                var authorId = Guid.NewGuid();
                db.Users.AddRange(
                    new User { Id = reviewerId, Email = $"rev_{reviewerId:N}@codebac.org", Role = UserRole.Reviewer, FullName = "Rev" },
                    new User { Id = authorId, Email = $"auth_{authorId:N}@codebac.org", Role = UserRole.Admin, FullName = "Auth" });
                var rev = new ContentRevision
                {
                    EntityType = "lesson",
                    EntityId = Guid.NewGuid(),
                    ContentSnapshot = "{}",
                    AuthorId = authorId,
                    Status = RevisionStatus.Rejected
                };
                db.ContentRevisions.Add(rev);
                await db.SaveChangesAsync();

                var revClient = _factory.CreateAuthenticatedClient(reviewerId, role: "reviewer");
                return await revClient.PostAsJsonAsync($"/api/v1/review/revisions/{rev.Id}/approve", new { comments = "" });
            }
            case 422:
            {
                using var customFactory = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
                {
                    s.RemoveAll<ICodeRunner>();
                    s.AddSingleton<ICodeRunner>(new ThrowingCodeRunner(
                        new UnprocessableEntityException("Semantic validation failed.")));
                }));
                var client = CreateAuthClient(customFactory);
                return await client.PostAsJsonAsync("/api/v1/code/run", new { language = "python", code = "print(1)", timeoutSeconds = 2 });
            }
            case 429:
            {
                using var customFactory = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
                {
                    s.RemoveAll<ICodeRunner>();
                    s.AddSingleton<ICodeRunner>(new StubOkCodeRunner());
                }));
                var client = CreateAuthClient(customFactory);
                HttpResponseMessage? last = null;
                for (var i = 0; i < 11; i++)
                {
                    last = await client.PostAsJsonAsync("/api/v1/code/run", new { language = "python", code = "print(1)", timeoutSeconds = 2 });
                }
                return last!;
            }
            case 500:
            {
                using var customFactory = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
                {
                    s.RemoveAll<ICodeRunner>();
                    s.AddSingleton<ICodeRunner>(new ThrowingCodeRunner(
                        new InvalidOperationException("INTERNAL_SECRET_DIAGNOSTIC_DO_NOT_LEAK")));
                }));
                var client = CreateAuthClient(customFactory);
                return await client.PostAsJsonAsync("/api/v1/code/run", new { language = "python", code = "print(1)", timeoutSeconds = 2 });
            }
            case 503:
            {
                using var customFactory = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
                {
                    s.RemoveAll<ICodeRunner>();
                    s.AddSingleton<ICodeRunner>(new ThrowingCodeRunner(
                        new ServiceUnavailableException("Execution engine down.", ErrorCodes.RunnerUnavailable)));
                }));
                var client = CreateAuthClient(customFactory);
                return await client.PostAsJsonAsync("/api/v1/code/run", new { language = "python", code = "print(1)", timeoutSeconds = 2 });
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(status));
        }
    }

    private HttpClient CreateAuthClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> customFactory)
    {
        var userId = Guid.NewGuid();
        var client = customFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");
        return client;
    }

    private sealed class StubOkCodeRunner : ICodeRunner
    {
        public Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default) =>
            Task.FromResult(new RunResult(true, "Success", 0, "1\n", "", 1));
    }

    private sealed class ThrowingCodeRunner : ICodeRunner
    {
        private readonly Exception _ex;
        public ThrowingCodeRunner(Exception ex) => _ex = ex;
        public Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default) =>
            Task.FromException<RunResult>(_ex);
    }
}
