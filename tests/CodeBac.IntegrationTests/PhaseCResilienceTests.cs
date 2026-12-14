using System.Net;
using System.Net.Http.Json;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Phase C hardening tests: email-confirmation enforcement on login, refresh-token
/// rotation, suspension blocking refresh, and the code-run rate limiter.
/// </summary>
public class PhaseCResilienceTests : IClassFixture<CustomWebApplicationFactory>, IClassFixture<TestWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _authFactory;
    private readonly HttpClient _client;
    private readonly TestWebApplicationFactory _factory;

    public PhaseCResilienceTests(CustomWebApplicationFactory authFactory, TestWebApplicationFactory factory)
    {
        _authFactory = authFactory;
        _client = authFactory.CreateClient();
        _factory = factory;
    }

    private static string ExtractRefreshToken(HttpResponseMessage response)
    {
        var setCookie = response.Headers
            .GetValues("Set-Cookie")
            .First(v => v.StartsWith("refresh_token="));
        return setCookie.Split(';')[0]["refresh_token=".Length..];
    }

    private async Task<string> RegisterAndConfirmStudentAsync(string email)
    {
        await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Phase C Student",
            email,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });

        using var scope = _authFactory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(appUser!);
        await userManager.ConfirmEmailAsync(appUser!, token);
        return email;
    }

    // ── Login email-confirmation enforcement ───────────────────────────

    [Fact]
    public async Task Login_WhenEmailNotConfirmed_Returns403_EMAIL_NOT_VERIFIED()
    {
        var email = $"unconfirmed_{Guid.NewGuid():N}@codebac.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Unconfirmed Student",
            email,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "SecurePassword123!" });

        login.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "A4 returns 403 EMAIL_NOT_VERIFIED when valid credentials belong to an unverified account");
    }

    // ── Refresh-token rotation ─────────────────────────────────────────

    [Fact]
    public async Task Refresh_WhenActive_RotatesToken_AndRevokesTheOldOne()
    {
        var email = await RegisterAndConfirmStudentAsync($"rotator_{Guid.NewGuid():N}@codebac.test");

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "SecurePassword123!" });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var rawToken = ExtractRefreshToken(login);
        rawToken.Should().NotBeNullOrWhiteSpace();

        // First refresh succeeds and issues a new access token.
        _client.DefaultRequestHeaders.Remove("Cookie");
        _client.DefaultRequestHeaders.Add("Cookie", $"refresh_token={rawToken}");
        var refresh1 = await _client.PostAsync("/api/v1/auth/refresh", null);
        refresh1.StatusCode.Should().Be(HttpStatusCode.OK);

        // Replaying the old (rotated) token must be rejected.
        var refresh2 = await _client.PostAsync("/api/v1/auth/refresh", null);
        refresh2.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "the old refresh token was revoked during rotation");
    }

    [Fact]
    public async Task Refresh_WhenAccountSuspended_Returns403_ACCOUNT_SUSPENDED()
    {
        var email = await RegisterAndConfirmStudentAsync($"suspendee_{Guid.NewGuid():N}@codebac.test");

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "SecurePassword123!" });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var rawToken = ExtractRefreshToken(login);

        // Suspend the account after login.
        using (var scope = _authFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var domainUser = await db.Users.FirstAsync(u => u.Email == email);
            domainUser.IsActive = false;
            await db.SaveChangesAsync();
        }

        _client.DefaultRequestHeaders.Remove("Cookie");
        _client.DefaultRequestHeaders.Add("Cookie", $"refresh_token={rawToken}");
        var refresh = await _client.PostAsync("/api/v1/auth/refresh", null);

        refresh.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "A4 returns 403 ACCOUNT_SUSPENDED when a suspended account attempts refresh");
    }

    // ── Code-run rate limiter ──────────────────────────────────────────

    [Fact]
    public async Task CodeRun_RateLimitsAfter10RequestsPerMinute_PerStudent()
    {
        // Unique user id → isolated limiter partition, independent of other tests.
        var client = _factory.CreateAuthenticatedClient(Guid.NewGuid());

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            var response = await client.PostAsJsonAsync("/api/v1/code/run", new
            {
                language = "python",
                code = "print('hi')",
                timeoutSeconds = 2
            });
            statuses.Add(response.StatusCode);
        }

        statuses.Count(s => s == HttpStatusCode.OK).Should().Be(10);
        statuses.Count(s => s == HttpStatusCode.TooManyRequests).Should().Be(1,
            "the 11th run inside the same fixed window must be rejected");
    }
}
