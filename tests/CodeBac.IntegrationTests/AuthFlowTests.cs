using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class AuthFlowTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public AuthFlowTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private static string ExtractRefreshToken(HttpResponseMessage response)
    {
        var setCookie = response.Headers
            .GetValues("Set-Cookie")
            .First(v => v.StartsWith("refresh_token=", StringComparison.Ordinal));
        return setCookie.Split(';')[0]["refresh_token=".Length..];
    }

    private async Task<(Guid UserId, string Email)> RegisterAndVerifyStudentAsync(
        CustomWebApplicationFactory? customFactory = null,
        string password = "SecurePassword123!")
    {
        var factory = customFactory ?? _factory;
        using var client = factory.CreateClient();
        var email = $"a4_student_{Guid.NewGuid():N}@codebac.test";

        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "A4 Student",
            email,
            password,
            confirmPassword = password
        });
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        appUser.Should().NotBeNull();
        var token = await userManager.GenerateEmailConfirmationTokenAsync(appUser!);

        var verifyResp = await client.PostAsJsonAsync("/api/v1/auth/verify-email", new
        {
            userId = appUser!.Id,
            token
        });
        verifyResp.StatusCode.Should().Be(HttpStatusCode.OK);

        return (appUser.Id, email);
    }

    [Fact]
    public async Task Register_Confirm_Login_Refresh_Logout()
    {
        var client = _factory.CreateClient();
        var email = $"flow_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        // 1. Register
        var register = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Flow Student",
            email,
            password,
            confirmPassword = password
        });
        register.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Resend verification alias works before confirmation
        var resendAlias = await client.PostAsJsonAsync("/api/v1/auth/resend-verification", new { email });
        resendAlias.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 3. Verify email via POST /auth/verify-email
        Guid userId;
        string token;
        using (var scope = _factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var appUser = await userManager.FindByEmailAsync(email);
            userId = appUser!.Id;
            token = await userManager.GenerateEmailConfirmationTokenAsync(appUser);
        }

        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-email", new { userId, token });
        verify.StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. Login returns aligned response envelope + streak + refresh cookie
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);

        var auth = await login.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        auth.Should().NotBeNull();
        auth!.AccessToken.Should().NotBeNullOrWhiteSpace();
        auth.ExpiresIn.Should().BeGreaterThan(0);
        auth.User.Id.Should().Be(userId);
        auth.User.FullName.Should().Be("Flow Student");
        auth.User.Role.Should().Be("student");
        auth.Streak.Current.Should().Be(1);
        auth.Streak.Longest.Should().Be(1);

        var refreshToken = ExtractRefreshToken(login);
        refreshToken.Should().NotBeNullOrWhiteSpace();

        // 5. Refresh rotates token
        using var refreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshReq.Headers.Add("Cookie", $"refresh_token={refreshToken}");
        var refreshResp = await client.SendAsync(refreshReq);
        refreshResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var rotatedToken = ExtractRefreshToken(refreshResp);
        rotatedToken.Should().NotBe(refreshToken);

        // 6. Logout revokes active token and clears cookie
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutReq.Headers.Add("Cookie", $"refresh_token={rotatedToken}");
        var logoutResp = await client.SendAsync(logoutReq);
        logoutResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var postLogoutRefresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        postLogoutRefresh.Headers.Add("Cookie", $"refresh_token={rotatedToken}");
        (await client.SendAsync(postLogoutRefresh)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UnverifiedEmail_Returns403_EMAIL_NOT_VERIFIED()
    {
        var client = _factory.CreateClient();
        var email = $"unverified_{Guid.NewGuid():N}@codebac.test";
        const string password = "SecurePassword123!";

        var reg = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Unverified Student",
            email,
            password,
            confirmPassword = password
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);

        // Wrong password still returns 401 so account status is not enumerated.
        var badPw = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "WrongPassword123!" });
        badPw.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Valid credentials with unconfirmed email return 403 EMAIL_NOT_VERIFIED.
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        login.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        login.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.EmailNotVerified);
    }

    [Fact]
    public async Task SuspendedAccount_Returns403_ACCOUNT_SUSPENDED()
    {
        var (userId, email) = await RegisterAndVerifyStudentAsync();
        const string password = "SecurePassword123!";
        var client = _factory.CreateClient();

        var loginBeforeSuspend = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        loginBeforeSuspend.StatusCode.Should().Be(HttpStatusCode.OK);
        var refreshToken = ExtractRefreshToken(loginBeforeSuspend);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var domainUser = await db.Users.SingleAsync(u => u.Id == userId);
            domainUser.IsActive = false;
            await db.SaveChangesAsync();
        }

        // Login returns 403 ACCOUNT_SUSPENDED.
        var loginAfter = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        loginAfter.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var loginDoc = JsonDocument.Parse(await loginAfter.Content.ReadAsStringAsync());
        loginDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AccountSuspended);

        // Refresh returns 403 ACCOUNT_SUSPENDED.
        using var refreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshReq.Headers.Add("Cookie", $"refresh_token={refreshToken}");
        var refreshAfter = await client.SendAsync(refreshReq);
        refreshAfter.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var refreshDoc = JsonDocument.Parse(await refreshAfter.Content.ReadAsStringAsync());
        refreshDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AccountSuspended);
    }

    [Fact]
    public async Task Lockout_Returns429_ACCOUNT_LOCKED()
    {
        using var isolatedFactory = new CustomWebApplicationFactory();
        var (_, email) = await RegisterAndVerifyStudentAsync(isolatedFactory);
        using var client = isolatedFactory.CreateClient();

        // Fail 5 times (Identity MaxFailedAccessAttempts = 5 triggers lockout on the 5th attempt).
        HttpResponseMessage? lockedResp = null;
        for (var i = 0; i < 6; i++)
        {
            lockedResp = await client.PostAsJsonAsync("/api/v1/auth/login", new
            {
                email,
                password = "WrongPassword999!"
            });

            if (lockedResp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                break;
            }
        }

        lockedResp.Should().NotBeNull();
        lockedResp!.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        lockedResp.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var doc = JsonDocument.Parse(await lockedResp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.AccountLocked);
    }

    [Fact]
    public async Task ChangePassword_RevokesOtherRefreshTokens()
    {
        using var isolatedFactory = new CustomWebApplicationFactory();
        var (_, email) = await RegisterAndVerifyStudentAsync(isolatedFactory);
        const string oldPassword = "SecurePassword123!";
        const string newPassword = "NewSecurePassword123!";
        using var client = isolatedFactory.CreateClient();

        // Session A (will change password and stay active)
        var loginA = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = oldPassword });
        loginA.StatusCode.Should().Be(HttpStatusCode.OK);
        var authA = await loginA.Content.ReadFromJsonAsync<AuthResponseDto>(TestJson.Options);
        var refreshA = ExtractRefreshToken(loginA);

        // Session B (other device — must be revoked)
        var loginB = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = oldPassword });
        loginB.StatusCode.Should().Be(HttpStatusCode.OK);
        var refreshB = ExtractRefreshToken(loginB);

        // Unauthenticated change-password -> 401
        (await client.PostAsJsonAsync("/api/v1/auth/change-password", new
        {
            currentPassword = oldPassword,
            newPassword,
            confirmPassword = newPassword
        })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Wrong current password -> 400 VALIDATION_ERROR
        using var wrongCurReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/change-password");
        wrongCurReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authA!.AccessToken);
        wrongCurReq.Content = JsonContent.Create(new
        {
            currentPassword = "WrongCurrentPassword1!",
            newPassword,
            confirmPassword = newPassword
        });
        var wrongCurResp = await client.SendAsync(wrongCurReq);
        wrongCurResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var wrongCurDoc = JsonDocument.Parse(await wrongCurResp.Content.ReadAsStringAsync());
        wrongCurDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);

        // Mismatched confirmPassword -> 400 VALIDATION_ERROR
        using var mismatchReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/change-password");
        mismatchReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authA.AccessToken);
        mismatchReq.Content = JsonContent.Create(new
        {
            currentPassword = oldPassword,
            newPassword,
            confirmPassword = "DifferentPassword123!"
        });
        (await client.SendAsync(mismatchReq)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Change password authenticated as Session A with Session A's refresh cookie
        using var changeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/change-password");
        changeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authA.AccessToken);
        changeReq.Headers.Add("Cookie", $"refresh_token={refreshA}");
        changeReq.Content = JsonContent.Create(new
        {
            currentPassword = oldPassword,
            newPassword,
            confirmPassword = newPassword
        });

        var changeResp = await client.SendAsync(changeReq);
        changeResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Session A keeps working (current session active)
        using var refreshAReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshAReq.Headers.Add("Cookie", $"refresh_token={refreshA}");
        (await client.SendAsync(refreshAReq)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Session B was revoked
        using var refreshBReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshBReq.Headers.Add("Cookie", $"refresh_token={refreshB}");
        (await client.SendAsync(refreshBReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // New password works for fresh login; old password fails
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = oldPassword })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = newPassword })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RefreshReuse_RevokesTokenFamily()
    {
        using var isolatedFactory = new CustomWebApplicationFactory();
        var (_, email) = await RegisterAndVerifyStudentAsync(isolatedFactory);
        using var client = isolatedFactory.CreateClient();

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "SecurePassword123!" });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var token1 = ExtractRefreshToken(login);

        // Rotate token1 -> token2
        using var refresh1Req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refresh1Req.Headers.Add("Cookie", $"refresh_token={token1}");
        var refresh1Resp = await client.SendAsync(refresh1Req);
        refresh1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var token2 = ExtractRefreshToken(refresh1Resp);

        // Replay already-rotated token1 -> reuse detected -> 401 AND revokes entire family including token2!
        using var replayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        replayReq.Headers.Add("Cookie", $"refresh_token={token1}");
        (await client.SendAsync(replayReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Now even the legitimate latest token2 in that family must fail!
        using var token2Req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        token2Req.Headers.Add("Cookie", $"refresh_token={token2}");
        (await client.SendAsync(token2Req)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Register_ConfirmPasswordMismatch_Returns400()
    {
        var client = _factory.CreateClient();

        var studentMismatch = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Mismatch Student",
            email = $"mismatch_s_{Guid.NewGuid():N}@codebac.test",
            password = "SecurePassword123!",
            confirmPassword = "DifferentPassword123!"
        });
        studentMismatch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        studentMismatch.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var sDoc = JsonDocument.Parse(await studentMismatch.Content.ReadAsStringAsync());
        sDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
        sDoc.RootElement.GetProperty("errors").EnumerateObject().Should().NotBeEmpty();

        var parentMismatch = await client.PostAsJsonAsync("/api/v1/auth/register/parent", new
        {
            fullName = "Mismatch Parent",
            email = $"mismatch_p_{Guid.NewGuid():N}@codebac.test",
            password = "SecurePassword123!",
            confirmPassword = "DifferentPassword123!",
            linkingCode = "12345678"
        });
        parentMismatch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        parentMismatch.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var pDoc = JsonDocument.Parse(await parentMismatch.Content.ReadAsStringAsync());
        pDoc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Register_DoesNotPersistGender()
    {
        var client = _factory.CreateClient();
        var email = $"nogender_{Guid.NewGuid():N}@codebac.test";

        // Even if a legacy client submits gender during registration, it must not be stored.
        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "No Gender Student",
            email,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!",
            gender = "Female"
        });
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == email);
        user.Gender.Should().BeNull();
    }
}

