using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace CodeBac.IntegrationTests;

public class CorrelationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CorrelationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ErrorResponse_ContainsCorrelationId()
    {
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());
        var customCorrelationId = $"trace-{Guid.NewGuid():N}";

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/lessons/{Guid.NewGuid()}");
        request.Headers.Add("X-Correlation-Id", customCorrelationId);

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be(customCorrelationId);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be(customCorrelationId);

        // Without an explicit request header, the generated header and JSON field still match.
        var autoResponse = await client.GetAsync("/api/v1/glossary?page=0");
        autoResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var generatedHeader = autoResponse.Headers.GetValues("X-Correlation-Id").Single();
        generatedHeader.Should().NotBeNullOrWhiteSpace();

        using var autoDoc = JsonDocument.Parse(await autoResponse.Content.ReadAsStringAsync());
        autoDoc.RootElement.GetProperty("correlationId").GetString().Should().Be(generatedHeader);

        // Overlong or non-ASCII client headers are sanitized to a fresh GUID without failing Kestrel.
        using var badRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/glossary?page=0");
        badRequest.Headers.TryAddWithoutValidation("X-Correlation-Id", "bad-non-ascii-\u00e9-" + new string('x', 200));
        var badHeaderResponse = await client.SendAsync(badRequest);
        badHeaderResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var sanitizedHeader = badHeaderResponse.Headers.GetValues("X-Correlation-Id").Single();
        Guid.TryParse(sanitizedHeader, out _).Should().BeTrue();
        using var sanitizedDoc = JsonDocument.Parse(await badHeaderResponse.Content.ReadAsStringAsync());
        sanitizedDoc.RootElement.GetProperty("correlationId").GetString().Should().Be(sanitizedHeader);
    }

    [Fact]
    public async Task CorrelationId_ForwardedToAiAndRunner()
    {
        var capturedAi = new ConcurrentQueue<(Uri Uri, string? CorrelationId)>();
        var capturedRunner = new ConcurrentQueue<(Uri Uri, string? CorrelationId)>();

        using var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AiService:BaseUrl"] = "https://ai.fake.local",
                    ["Runner:BaseUrl"] = "https://runner.fake.local",
                    ["Runner:UseLocalSandbox"] = "false"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.Configure<HttpClientFactoryOptions>(nameof(IAiService), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b =>
                    {
                        b.PrimaryHandler = new RecordingHandler(
                            capturedAi,
                            """{"answer":"Try breaking the problem down.","sources":[{"sourceType":"lesson","sourceId":"l-1","title":"Lesson 1"}],"outOfScope":false}""");
                    });
                });

                services.Configure<HttpClientFactoryOptions>(nameof(ICodeRunner), opts =>
                {
                    opts.HttpMessageHandlerBuilderActions.Add(b =>
                    {
                        b.PrimaryHandler = new RecordingHandler(
                            capturedRunner,
                            """{"success":true,"executionStatus":"Success","exitCode":0,"stdout":"ok","stderr":"","executionTimeMs":5}""");
                    });
                });
            });
        });

        var studentId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            db.Users.Add(new User
            {
                Id = studentId,
                FullName = "Correlation Student",
                Email = $"corr_{studentId:N}@codebac.test",
                Role = UserRole.Student,
                IsActive = true,
                EmailVerified = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName);
        client.DefaultRequestHeaders.Add("X-Test-User-Id", studentId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "student");

        var aiCorrelation = $"corr-ai-{Guid.NewGuid():N}";
        using var aiReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/tutor")
        {
            Content = JsonContent.Create(new { query = "What is a variable?" })
        };
        aiReq.Headers.Add("X-Correlation-Id", aiCorrelation);
        var aiResp = await client.SendAsync(aiReq);
        aiResp.StatusCode.Should().Be(HttpStatusCode.OK);
        aiResp.Headers.GetValues("X-Correlation-Id").Single().Should().Be(aiCorrelation);

        var runnerCorrelation = $"corr-runner-{Guid.NewGuid():N}";
        using var runReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/code/run")
        {
            Content = JsonContent.Create(new RunRequest("python", "print('ok')"))
        };
        runReq.Headers.Add("X-Correlation-Id", runnerCorrelation);
        var runResp = await client.SendAsync(runReq);
        runResp.StatusCode.Should().Be(HttpStatusCode.OK);
        runResp.Headers.GetValues("X-Correlation-Id").Single().Should().Be(runnerCorrelation);

        capturedAi.Should().Contain(
            x => x.Uri.AbsolutePath.EndsWith("/tutor/ask", StringComparison.OrdinalIgnoreCase)
                 && x.CorrelationId == aiCorrelation,
            "the AI HTTP call initiated by POST /api/v1/ai/tutor must carry the caller's X-Correlation-Id");

        capturedRunner.Should().Contain(
            x => x.Uri.AbsolutePath.EndsWith("/run", StringComparison.OrdinalIgnoreCase)
                 && x.CorrelationId == runnerCorrelation,
            "the Runner HTTP call initiated by POST /api/v1/code/run must carry the caller's X-Correlation-Id");
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(Uri Uri, string? CorrelationId)> _captured;
        private readonly string _jsonBody;

        public RecordingHandler(ConcurrentQueue<(Uri Uri, string? CorrelationId)> captured, string jsonBody)
        {
            _captured = captured;
            _jsonBody = jsonBody;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var correlationId = request.Headers.TryGetValues("X-Correlation-Id", out var vals)
                ? vals.FirstOrDefault()
                : null;
            _captured.Enqueue((request.RequestUri!, correlationId));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_jsonBody, Encoding.UTF8, "application/json")
            });
        }
    }
}

