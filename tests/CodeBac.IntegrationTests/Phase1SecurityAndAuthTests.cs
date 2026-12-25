using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeBac.Application.DTOs.Auth;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Controllers;
using CodeBac.WebApi.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace CodeBac.IntegrationTests;

public class Phase1SecurityAndAuthTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public Phase1SecurityAndAuthTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    // =========================================================================
    // R1.1 & R1.2 — JWT Key Replacement & Old Key Rejection
    // =========================================================================
    [Fact]
    public void TokenSignedWithOldKey_IsRejectedByNewKeyValidation()
    {
        var oldKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("CodeBac_Super_Secret_Key_For_Jwt_Token_Generation_2026_Minimum_32_Bytes!"));
        var newKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("Integration_Test_Signing_Key_For_Jwt_Verification_Min_32_Bytes!"));

        // Generate token using the former (compromised) secret
        var oldCreds = new SigningCredentials(oldKey, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: "CodeBacApi",
            audience: "CodeBacClient",
            claims: [new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: oldCreds);
        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);

        // Validation parameters using the active replacement secret
        var validationParams = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "CodeBacApi",
            ValidateAudience = true,
            ValidAudience = "CodeBacClient",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = newKey,
            ValidateLifetime = true
        };

        var handler = new JwtSecurityTokenHandler();
        var act = () => handler.ValidateToken(tokenString, validationParams, out _);

        act.Should().Throw<SecurityTokenInvalidSignatureException>("token signed with old key must be rejected");
    }

    // =========================================================================
    // R1.7 — JwtOptions Validation
    // =========================================================================
    [Fact]
    public void JwtOptions_Validation_FailsWhenKeyIsLessThan32Bytes()
    {
        var options = new JwtOptions
        {
            Key = "short_key_under_32_bytes!",
            Issuer = "CodeBacApi",
            Audience = "CodeBacClient"
        };

        var context = new ValidationContext(options);
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(options, context, results, validateAllProperties: true);

        isValid.Should().BeFalse();
        results.Should().Contain(r => r.ErrorMessage!.Contains("at least 32 bytes"));
    }

    [Fact]
    public void JwtOptions_Validation_SucceedsWhenKeyIsAtLeast32Bytes()
    {
        var options = new JwtOptions
        {
            Key = "valid_secure_jwt_key_that_is_at_least_32_bytes_long!",
            Issuer = "CodeBacApi",
            Audience = "CodeBacClient",
            ExpiresMinutes = 30
        };

        var context = new ValidationContext(options);
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(options, context, results, validateAllProperties: true);

        isValid.Should().BeTrue();
        results.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "CodeBacClient")]
    [InlineData("CodeBacApi", "")]
    public void JwtOptions_Validation_FailsWhenIssuerOrAudienceIsEmpty(string issuer, string audience)
    {
        var options = new JwtOptions
        {
            Key = "valid_secure_jwt_key_that_is_at_least_32_bytes_long!",
            Issuer = issuer,
            Audience = audience
        };

        var context = new ValidationContext(options);
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(options, context, results, validateAllProperties: true);

        isValid.Should().BeFalse();
    }

    // =========================================================================
    // R3 — Parent Confirmation Email & Resend Confirmation
    // =========================================================================
    [Fact]
    public async Task R3_1_RegisterParent_CallsSendEmailConfirmationAsyncExactlyOnce()
    {
        _factory.EmailSender.SentConfirmationEmails.Clear();

        // 1. Register a student to obtain a valid linking code
        var studentEmail = $"student_p_{Guid.NewGuid():N}@codebac.test";
        var studentRegisterResponse = await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Student For Parent",
            email = studentEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });
        studentRegisterResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var student = await db.Users.FirstAsync(u => u.Email == studentEmail);
        var linkingCode = await db.ParentLinkingCodes.FirstAsync(c => c.StudentId == student.Id);

        _factory.EmailSender.SentConfirmationEmails.Clear();

        // 2. Register parent with the code
        var parentEmail = $"parent_{Guid.NewGuid():N}@codebac.test";
        var parentRegisterResponse = await _client.PostAsJsonAsync("/api/v1/auth/register/parent", new
        {
            fullName = "Parent User Test",
            email = parentEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!",
            linkingCode = linkingCode.Code
        });

        parentRegisterResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // 3. Verify exactly one confirmation email was sent to parent
        _factory.EmailSender.SentConfirmationEmails.Should().ContainSingle();
        var sent = _factory.EmailSender.SentConfirmationEmails[0];
        sent.Email.Should().Be(parentEmail);
        sent.Name.Should().Be("Parent User Test");
        sent.Link.Should().NotBeNullOrWhiteSpace();
        sent.Link.Should().Contain("confirm-email");
    }

    [Fact]
    public async Task R3_2_RegisterParent_WithInvalidOrUsedCode_DoesNotSendEmail_AndDoesNotCreateUser()
    {
        _factory.EmailSender.SentConfirmationEmails.Clear();

        var invalidParentEmail = $"invalid_parent_{Guid.NewGuid():N}@codebac.test";
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register/parent", new
        {
            fullName = "Should Not Exist",
            email = invalidParentEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!",
            linkingCode = "INVALID-CODE-9999"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _factory.EmailSender.SentConfirmationEmails.Should().BeEmpty();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var userExists = await db.Users.AnyAsync(u => u.Email == invalidParentEmail);
        userExists.Should().BeFalse();
    }

    [Fact]
    public async Task R3_3_and_R3_4_ResendConfirmation_Returns204_AndSendsOnlyForUnconfirmedExistingUser()
    {
        _factory.EmailSender.SentConfirmationEmails.Clear();

        // Case A: Unconfirmed existing user
        var unconfirmedEmail = $"unconfirmed_{Guid.NewGuid():N}@codebac.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Unconfirmed User",
            email = unconfirmedEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });

        _factory.EmailSender.SentConfirmationEmails.Clear();

        var resendUnconfirmedResp = await _client.PostAsJsonAsync("/api/v1/auth/resend-confirmation", new { email = unconfirmedEmail });
        resendUnconfirmedResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _factory.EmailSender.SentConfirmationEmails.Should().ContainSingle();
        _factory.EmailSender.SentConfirmationEmails[0].Email.Should().Be(unconfirmedEmail);

        // Case B: Confirmed existing user
        _factory.EmailSender.SentConfirmationEmails.Clear();
        using (var scope = _factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = await userManager.FindByEmailAsync(unconfirmedEmail);
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user!);
            await userManager.ConfirmEmailAsync(user!, token);
        }

        var resendConfirmedResp = await _client.PostAsJsonAsync("/api/v1/auth/resend-confirmation", new { email = unconfirmedEmail });
        resendConfirmedResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _factory.EmailSender.SentConfirmationEmails.Should().BeEmpty();

        // Case C: Non-existing email
        _factory.EmailSender.SentConfirmationEmails.Clear();
        var nonExistingEmail = $"ghost_{Guid.NewGuid():N}@codebac.test";
        var resendGhostResp = await _client.PostAsJsonAsync("/api/v1/auth/resend-confirmation", new { email = nonExistingEmail });
        resendGhostResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _factory.EmailSender.SentConfirmationEmails.Should().BeEmpty();
    }

    // =========================================================================
    // R4 — Gender Validation HTTP Tests (NFR-SECU-003: profile update only)
    // =========================================================================
    [Fact]
    public async Task R4_1_UpdateProfile_WithInvalidGender_Returns400_Not500()
    {
        var email = $"invalid_gender_{Guid.NewGuid():N}@codebac.test";
        var reg = await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Invalid Gender User",
            email,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });
        reg.StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var appUser = await userManager.FindByEmailAsync(email);
        var confirmToken = await userManager.GenerateEmailConfirmationTokenAsync(appUser!);
        await userManager.ConfirmEmailAsync(appUser!, confirmToken);
        var tokenService = scope.ServiceProvider.GetRequiredService<TokenService>();
        var accessToken = tokenService.GenerateAccessToken(appUser!, ["Student"]);

        using var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/users/profile");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = JsonContent.Create(new { fullName = "Invalid Gender User", gender = "xyz" });

        var response = await _client.SendAsync(req);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain("gender", "ProblemDetails should describe the gender binding failure");
    }

    [Fact]
    public async Task R4_2_RegisterStudent_IgnoresGender_AndProfileUpdateSetsGenderFemale()
    {
        var email = $"female_{Guid.NewGuid():N}@codebac.test";
        var payload = new
        {
            fullName = "Female Student",
            email = email,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!",
            gender = "Female"
        };

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register/student", payload);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var tokenService = scope.ServiceProvider.GetRequiredService<TokenService>();

        var userAfterRegister = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email);
        userAfterRegister.Should().NotBeNull();
        userAfterRegister!.Gender.Should().BeNull("NFR-SECU-003: registration never stores gender");

        var appUser = await userManager.FindByEmailAsync(email);
        var confirmToken = await userManager.GenerateEmailConfirmationTokenAsync(appUser!);
        await userManager.ConfirmEmailAsync(appUser!, confirmToken);
        var accessToken = tokenService.GenerateAccessToken(appUser!, ["Student"]);

        using var updateReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/users/profile");
        updateReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        updateReq.Content = JsonContent.Create(new { gender = "Female" });
        (await _client.SendAsync(updateReq)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var userAfterUpdate = await db.Users.AsNoTracking().SingleAsync(u => u.Email == email);
        userAfterUpdate.Gender.Should().Be(GenderType.Female);
    }

    // =========================================================================
    // R5 — Streaks Only For Students (Deterministic via TimeProvider)
    // =========================================================================
    [Fact]
    public async Task R5_1_ConfirmedParentLogin_CreatesZeroStreaksRows()
    {
        // 1. Create student and code
        var studentEmail = $"student_s_{Guid.NewGuid():N}@codebac.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Student For Parent Streak Test",
            email = studentEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var student = await db.Users.FirstAsync(u => u.Email == studentEmail);
        var linkingCode = await db.ParentLinkingCodes.FirstAsync(c => c.StudentId == student.Id);

        // 2. Create parent
        var parentEmail = $"parent_streak_{Guid.NewGuid():N}@codebac.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register/parent", new
        {
            fullName = "Parent No Streak User",
            email = parentEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!",
            linkingCode = linkingCode.Code
        });

        // 3. Confirm parent email
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var parentAppUser = await userManager.FindByEmailAsync(parentEmail);
        var token = await userManager.GenerateEmailConfirmationTokenAsync(parentAppUser!);
        await userManager.ConfirmEmailAsync(parentAppUser!, token);

        // 4. Log in as parent
        var loginResp = await _client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = parentEmail,
            password = "SecurePassword123!"
        });
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. Verify no streak row exists
        var streak = await db.Streaks.FirstOrDefaultAsync(s => s.StudentId == parentAppUser!.Id);
        streak.Should().BeNull("parents must not have streak records");
    }

    [Fact]
    public async Task R5_2_ConfirmedStudentLogin_UpdatesStreakDeterministically()
    {
        var studentEmail = $"streak_student_{Guid.NewGuid():N}@codebac.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register/student", new
        {
            fullName = "Deterministic Streak Student",
            email = studentEmail,
            password = "SecurePassword123!",
            confirmPassword = "SecurePassword123!"
        });

        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        var appUser = await userManager.FindByEmailAsync(studentEmail);
        var confirmToken = await userManager.GenerateEmailConfirmationTokenAsync(appUser!);
        await userManager.ConfirmEmailAsync(appUser!, confirmToken);

        // Day 1 Login (Cairo day 1)
        var day1 = new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero);
        _factory.TimeProvider.SetUtcNow(day1);

        var login1 = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email = studentEmail, password = "SecurePassword123!" });
        login1.StatusCode.Should().Be(HttpStatusCode.OK);

        var streak1 = await db.Streaks.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == appUser!.Id);
        streak1.Should().NotBeNull();
        streak1!.CurrentStreak.Should().Be(1);

        // Same-day login (no-op branch: must not increment or reset streak)
        _factory.TimeProvider.SetUtcNow(day1.AddHours(3));
        var sameDayLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email = studentEmail, password = "SecurePassword123!" });
        sameDayLogin.StatusCode.Should().Be(HttpStatusCode.OK);

        var streakSameDay = await db.Streaks.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == appUser!.Id);
        streakSameDay!.CurrentStreak.Should().Be(1);
        streakSameDay.LongestStreak.Should().Be(1);

        // Day 2 Login (Consecutive Cairo day)
        var day2 = day1.AddDays(1);
        _factory.TimeProvider.SetUtcNow(day2);

        var login2 = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email = studentEmail, password = "SecurePassword123!" });
        login2.StatusCode.Should().Be(HttpStatusCode.OK);

        var streak2 = await db.Streaks.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == appUser!.Id);
        streak2!.CurrentStreak.Should().Be(2);
        streak2.LongestStreak.Should().Be(2);

        // Day 5 Login (Gap of 3 days > 1 day -> reset to 1)
        var day5 = day2.AddDays(3);
        _factory.TimeProvider.SetUtcNow(day5);

        var login3 = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email = studentEmail, password = "SecurePassword123!" });
        login3.StatusCode.Should().Be(HttpStatusCode.OK);

        var streak3 = await db.Streaks.AsNoTracking().FirstOrDefaultAsync(s => s.StudentId == appUser!.Id);
        streak3!.CurrentStreak.Should().Be(1);
        streak3.LongestStreak.Should().Be(2, "longest streak is retained even when current resets");
    }

    // =========================================================================
    // R6 — Cancellation & Client Abort Middleware Unit Tests
    // =========================================================================
    [Fact]
    public async Task R6_1_ExceptionHandlingMiddleware_OnClientCancellation_Returns499AndLogsDebug()
    {
        var logger = new TestLogger<ExceptionHandlingMiddleware>();
        var middleware = new ExceptionHandlingMiddleware(
            next: (ctx) => throw new OperationCanceledException(ctx.RequestAborted),
            logger: logger);

        var context = new DefaultHttpContext();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        context.RequestAborted = cts.Token;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(499);
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Debug && e.Message.Contains("Request aborted by client"));
    }

    [Fact]
    public async Task R6_2_ExceptionHandlingMiddleware_OnServerCancellationWithoutClientAbort_Returns500AndLogsError()
    {
        var logger = new TestLogger<ExceptionHandlingMiddleware>();
        var middleware = new ExceptionHandlingMiddleware(
            next: (ctx) => throw new OperationCanceledException(),
            logger: logger);

        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(500);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Error);
    }
}

// =============================================================================
// Integration Test WebApplicationFactory & Doubles
// =============================================================================
public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    public TestEmailSender EmailSender { get; } = new();
    public TestTimeProvider TimeProvider { get; } = new(DateTimeOffset.UtcNow);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        TestConfiguration.ApplyHostOverrides(builder);

        builder.ConfigureServices(services =>
        {
            TestConfiguration.ApplyDatabaseOverride(services);
            TestConfiguration.ApplyJwtFallback(services);

            var emailDescriptors = services.Where(d => d.ServiceType == typeof(IEmailSender)).ToList();
            foreach (var d in emailDescriptors) services.Remove(d);
            services.AddSingleton<IEmailSender>(EmailSender);

            var timeDescriptors = services.Where(d => d.ServiceType == typeof(TimeProvider)).ToList();
            foreach (var d in timeDescriptors) services.Remove(d);
            services.AddSingleton<TimeProvider>(TimeProvider);
        });
    }
}

public class TestTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public TestTimeProvider(DateTimeOffset initialUtcNow)
    {
        _utcNow = initialUtcNow;
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void SetUtcNow(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }
}

public class TestEmailSender : IEmailSender
{
    public List<(string Email, string Name, string Link)> SentConfirmationEmails { get; } = new();
    public List<(string Email, string Name, string Link)> SentPasswordResets { get; } = new();

    public Task SendEmailConfirmationAsync(string toEmail, string fullName, string confirmationLink, CancellationToken ct = default)
    {
        SentConfirmationEmails.Add((toEmail, fullName, confirmationLink));
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string toEmail, string fullName, string resetLink, CancellationToken ct = default)
    {
        SentPasswordResets.Add((toEmail, fullName, resetLink));
        return Task.CompletedTask;
    }
}

public class TestLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
