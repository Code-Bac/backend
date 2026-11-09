using CodeBac.Application;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
using Microsoft.EntityFrameworkCore;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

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
