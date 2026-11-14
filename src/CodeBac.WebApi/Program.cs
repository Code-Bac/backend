using CodeBac.Application;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.BackgroundJobs;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
using CodeBac.WebApi.Support;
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
    options.UseNpgsql(connectionString));

// ── Identity + JWT ─────────────────────────────────────────────────
builder.Services.AddIdentityServices(builder.Configuration);

// ── CORS ───────────────────────────────────────────────────────────
builder.Services.AddCorsPolicies(builder.Configuration);

// ── Rate Limiting ──────────────────────────────────────────────────
builder.Services.AddRateLimitingPolicies();

// ── Application Layer ──────────────────────────────────────────────
builder.Services.AddApplication();
builder.Services.AddAssessmentOptions(builder.Configuration);

// ── Services ───────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<IEmailSender, EmailSender>();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<IWeakTopicService, WeakTopicService>();
// ── Runner & AI Proxies (Sprint 3) ─────────────────────────────────
builder.Services.AddSingleton<IAiFeedbackQueue, AiFeedbackQueue>();
builder.Services.AddHttpClient<ICodeRunner, CodeRunnerClient>(client =>
{
    var baseUrl = builder.Configuration["Runner:BaseUrl"];
    if (!string.IsNullOrWhiteSpace(baseUrl))
    {
        client.BaseAddress = new Uri(baseUrl);
    }
    client.Timeout = TimeSpan.FromSeconds(8); // 8.0s transport deadline
});

builder.Services.AddHttpClient<IAiService, AiServiceClient>(client =>
{
    var baseUrl = builder.Configuration["AiService:BaseUrl"];
    if (!string.IsNullOrWhiteSpace(baseUrl))
    {
        client.BaseAddress = new Uri(baseUrl);
    }
    client.Timeout = TimeSpan.FromSeconds(10);
});

// ── Background Workers (Sprint 3) ──────────────────────────────────
builder.Services.AddHostedService<SubmissionOrphanRecoveryWorker>();
builder.Services.AddHostedService<AiFeedbackWorker>();
builder.Services.AddHostedService<MockExamExpirationWorker>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    });

// ── Swagger ────────────────────────────────────────────────────────
builder.Services.AddSwaggerServices();

var app = builder.Build();

// ── Middleware Pipeline ────────────────────────────────────────────
app.UseCodeBacMiddleware();

// Sprint 6: development-only sample curriculum so the API is explorable on first run.
if (app.Environment.IsDevelopment())
{
    await DevelopmentDataSeeder.SeedAsync(app.Services);
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseSerilogRequestLogging();
app.UseCors("VercelPolicy");
app.MapControllers();

app.Run();
