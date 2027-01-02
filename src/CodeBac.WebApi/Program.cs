using System.Security.Claims;
using System.Text.Json;
using CodeBac.Application;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.BackgroundJobs;
using CodeBac.Infrastructure.Http;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Persistence.Seeders;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
using CodeBac.WebApi.Middleware;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 512 * 1024; // 512 KB global ceiling
});

if (builder.Environment.IsDevelopment())
{
    builder.Configuration
        .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
}

// ── Serilog ────────────────────────────────────────────────────────
builder.Host.UseSerilog((ctx, services, lc) => lc
    .ReadFrom.Configuration(ctx.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: Program.ConsoleOutputTemplate));

// ── Database ───────────────────────────────────────────────────────
// "DatabaseProvider" (optional) selects a named connection string, e.g. "Local" or "Neon".
// When it is not set, the standard "DefaultConnection" is used.
// Real connection strings must come from user-secrets / environment variables, never appsettings.json.
var activeProvider = builder.Configuration["DatabaseProvider"];
var connectionString = string.IsNullOrWhiteSpace(activeProvider)
    ? builder.Configuration.GetConnectionString("DefaultConnection")
    : builder.Configuration.GetConnectionString(activeProvider);

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Database connection string is missing or empty. " +
        "Set 'ConnectionStrings__DefaultConnection' via environment variables in production " +
        "or 'dotnet user-secrets set \"ConnectionStrings:DefaultConnection\" \"<value>\"' in development.");
}

Log.Information("Using database connection: {Provider}", activeProvider ?? "DefaultConnection");

builder.Services.AddDbContext<CodeBacDbContext>(options =>
    options.UseNpgsql(
        connectionString,
        npgsql => npgsql.MigrationsAssembly(typeof(CodeBacDbContext).Assembly.FullName)));

// ── Identity + JWT ─────────────────────────────────────────────────
builder.Services.AddIdentityServices(builder.Configuration);
builder.Services.AddForwardedHeadersConfiguration(builder.Configuration);
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});

// ── CORS ───────────────────────────────────────────────────────────
builder.Services.AddCorsPolicies(builder.Configuration, builder.Environment);

// ── Rate Limiting ──────────────────────────────────────────────────
builder.Services.AddRateLimitingPolicies(builder.Configuration);

// ── Application Layer ──────────────────────────────────────────────
builder.Services.AddApplication();
builder.Services.AddAssessmentOptions(builder.Configuration);
builder.Services.AddRunnerOptions(builder.Configuration, builder.Environment);
builder.Services.AddIdempotencyOptions(builder.Configuration);
builder.Services.AddAiServiceOptions(builder.Configuration, builder.Environment);
builder.Services.AddParentLinkingOptions(builder.Configuration);
builder.Services.AddContentManagement();

// ── Services ───────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<IEmailSender, EmailSender>();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<IWeakTopicService, WeakTopicService>();
builder.Services.AddScoped<IRecommendationService, RecommendationService>();
builder.Services.AddScoped<IPointsService, PointsService>();
builder.Services.AddScoped<ILessonCompletionService, LessonCompletionService>();
builder.Services.AddScoped<IHintService, HintService>();
builder.Services.AddScoped<IParentLinkingService, ParentLinkingService>();
builder.Services.AddScoped<ISearchService, SearchService>();
builder.Services.AddScoped<IProgressOverviewService, ProgressOverviewService>();
builder.Services.AddSingleton<IIdempotencyService, IdempotencyService>();
// ── Runner & AI Proxies (Sprint 3 / F1 HTTP resilience) ────────────
builder.Services.AddTransient<CorrelationIdDelegatingHandler>();
builder.Services.AddSingleton<IAiFeedbackQueue, AiFeedbackQueue>();
builder.Services.AddResilientHttpClients();

// ── Background Workers (Sprint 3) ──────────────────────────────────
builder.Services.AddHostedService<SubmissionOrphanRecoveryWorker>();
builder.Services.AddHostedService<AiFeedbackWorker>();
builder.Services.AddHostedService<AttemptExpirationWorker>();
builder.Services.AddHostedService<IdempotencyCleanupWorker>();

builder.Services.AddScoped<FluentValidationActionFilter>();
builder.Services.AddControllers(options =>
    {
        options.Filters.AddService<FluentValidationActionFilter>();
    })
    .AddJsonOptions(options =>
    {
        CodeBacJsonOptions.Configure(options.JsonSerializerOptions);
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = ProblemDetailsWriter.CreateValidationErrorResult;
    });

// ── Swagger ────────────────────────────────────────────────────────
builder.Services.AddSwaggerServices();

var app = builder.Build();

// ── Auto-migrate (Render / containerized production deploys) ───────
// Opt-in via Database:AutoMigrate=true (enabled in render.yaml; false by default).
if (app.Configuration.GetValue<bool>("Database:AutoMigrate"))
{
    await using var migrateScope = app.Services.CreateAsyncScope();
    var migrateDb = migrateScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    if (migrateDb.Database.IsRelational())
    {
        app.Logger.LogInformation("Applying pending EF Core database migrations (Database:AutoMigrate=true)...");
        await migrateDb.Database.MigrateAsync();
        app.Logger.LogInformation("EF Core database migrations are up to date.");
    }
}

// ── Identity roles (always ensure required roles exist on clean DBs) ─
await using (var roleScope = app.Services.CreateAsyncScope())
{
    var roleDb = roleScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    var roleManager = roleScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    await IdentityRoleSeeder.EnsureRolesAsync(roleDb, roleManager);
}

// ── Curriculum seed (Sprint 6) ─────────────────────────────────────
// Seed:Curriculum=true forces the seed in any environment (used for Render/Neon
// provisioning). In Development the seeder also runs on startup, but it is idempotent:
// milestone badges are matched by title and the curriculum by its subject natural key.
var seedCurriculum = app.Configuration.GetValue<bool>("Seed:Curriculum");
if (seedCurriculum || app.Environment.IsDevelopment())
{
    await using var seedScope = app.Services.CreateAsyncScope();
    var seedDb = seedScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    await CurriculumSeeder.SeedAsync(seedDb, app.Logger);
}

// ── Optional First-Secondary question bank import (AI-4) ───────────
// Strictly opt-in (Seed:ImportQuestionBank=false by default) so existing tests and
// minimal installs keep only the curated 585-question CurriculumSeeder baseline.
if (app.Configuration.GetValue<bool>("Seed:ImportQuestionBank"))
{
    var bankPath = app.Configuration["Seed:QuestionBankPath"];
    if (string.IsNullOrWhiteSpace(bankPath) || !File.Exists(bankPath))
    {
        app.Logger.LogWarning(
            "Seed:ImportQuestionBank is true, but Seed:QuestionBankPath ('{Path}') is empty or does not exist; skipping import.",
            bankPath);
    }
    else
    {
        await using var bankScope = app.Services.CreateAsyncScope();
        var bankDb = bankScope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
        await QuestionBankImporter.ImportFromFileAsync(bankDb, bankPath, app.Logger);
    }
}

// Opt-in one-shot CLI seed/import exit (never enabled in appsettings*.json).
if (app.Configuration.GetValue<bool>("Seed:ExitAfterSeed"))
{
    app.Logger.LogInformation("Seed:ExitAfterSeed is true; exiting cleanly after seeding/import.");
    return;
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Forwarded headers must run first so RemoteIpAddress and Request.Scheme reflect the edge proxy.
app.UseForwardedHeaders();

// Correlation ID must wrap Serilog request logging, CORS preflight, and downstream middleware
// so every response and log line carries X-Correlation-Id.
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("CorrelationId", httpContext.TraceIdentifier);
        var userId = httpContext.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (Guid.TryParse(userId, out var parsedUserId))
        {
            diagnosticContext.Set("UserId", parsedUserId);
        }
    };
});
app.UseCors("VercelPolicy");
app.UseCodeBacMiddleware();
app.MapControllers();

app.Run();

public partial class Program
{
    public const string ConsoleOutputTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj} {Properties:j}{NewLine}{Exception}";
}
