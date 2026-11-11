using CodeBac.Application;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.BackgroundJobs;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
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
var activeProvider = builder.Configuration["DatabaseProvider"] ?? "Local";
var connectionString = builder.Configuration.GetConnectionString(activeProvider)
    ?? builder.Configuration.GetConnectionString("DefaultConnection");

Log.Information("Using database provider: {Provider}", activeProvider);

builder.Services.AddDbContext<CodeBacDbContext>(options =>
    options.UseNpgsql(connectionString));

// ── Identity + JWT ─────────────────────────────────────────────────
builder.Services.AddIdentityServices(builder.Configuration);

// ── CORS ───────────────────────────────────────────────────────────
builder.Services.AddCorsPolicies(builder.Configuration);

// ── Application Layer ──────────────────────────────────────────────
builder.Services.AddApplication();

// ── Services ───────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<IEmailSender, EmailSender>();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();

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

builder.Services.AddControllers();

// ── Swagger ────────────────────────────────────────────────────────
builder.Services.AddSwaggerServices();

var app = builder.Build();

// ── Middleware Pipeline ────────────────────────────────────────────
app.UseCodeBacMiddleware();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseSerilogRequestLogging();
app.UseCors("VercelPolicy");
app.MapControllers();

app.Run();
