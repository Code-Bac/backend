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
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// ── Serilog ────────────────────────────────────────────────────────
builder.Host.UseSerilog((ctx, lc) => lc
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());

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

// ── CORS ───────────────────────────────────────────────────────────
builder.Services.AddCorsPolicies(builder.Configuration);

// ── Rate Limiting ──────────────────────────────────────────────────
builder.Services.AddRateLimitingPolicies();

// ── Application Layer ──────────────────────────────────────────────
builder.Services.AddApplication();
builder.Services.AddAssessmentOptions(builder.Configuration);
builder.Services.AddRunnerOptions(builder.Configuration);
builder.Services.AddIdempotencyOptions(builder.Configuration);
builder.Services.AddAiServiceOptions(builder.Configuration);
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
// ── Runner & AI Proxies (Sprint 3) ─────────────────────────────────
builder.Services.AddTransient<CorrelationIdDelegatingHandler>();
builder.Services.AddSingleton<IAiFeedbackQueue, AiFeedbackQueue>();
builder.Services.AddHttpClient<ICodeRunner, CodeRunnerClient>(client =>
{
    var baseUrl = builder.Configuration["Runner:BaseUrl"];
    if (!string.IsNullOrWhiteSpace(baseUrl))
    {
        client.BaseAddress = new Uri(baseUrl);
    }
    // Shared secret for the sandboxed runner (Runner:InternalKey here,
    // RUNNER_INTERNAL_KEY on the runner side) — sent only when configured.
    var runnerKey = builder.Configuration["Runner:InternalKey"];
    if (!string.IsNullOrWhiteSpace(runnerKey))
    {
        client.DefaultRequestHeaders.Add("X-Internal-Key", runnerKey);
    }
    client.Timeout = TimeSpan.FromSeconds(8); // 8.0s transport deadline
})
.AddHttpMessageHandler<CorrelationIdDelegatingHandler>();

builder.Services.AddHttpClient<IAiService, AiServiceClient>(client =>
{
    var baseUrl = builder.Configuration["AiService:BaseUrl"];
    if (!string.IsNullOrWhiteSpace(baseUrl))
    {
        client.BaseAddress = new Uri(baseUrl);
    }

    // Shared secret for codebac-ai (AiService:InternalKey) — sent only when configured, never logged.
    var internalKey = builder.Configuration["AiService:InternalKey"];
    if (!string.IsNullOrWhiteSpace(internalKey))
    {
        client.DefaultRequestHeaders.Add("X-Internal-Key", internalKey);
    }

    var timeoutSeconds = builder.Configuration.GetValue<int?>("AiService:TimeoutSeconds") ?? 10;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 120));
})
.AddHttpMessageHandler<CorrelationIdDelegatingHandler>();

// ── Background Workers (Sprint 3) ──────────────────────────────────
builder.Services.AddHostedService<SubmissionOrphanRecoveryWorker>();
builder.Services.AddHostedService<AiFeedbackWorker>();
builder.Services.AddHostedService<AttemptExpirationWorker>();
builder.Services.AddHostedService<IdempotencyCleanupWorker>();

builder.Services.AddControllers()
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

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Correlation ID must wrap Serilog request logging, CORS preflight, and downstream middleware
// so every response and log line carries X-Correlation-Id.
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging();
app.UseCors("VercelPolicy");
app.UseCodeBacMiddleware();
app.MapControllers();

app.Run();
