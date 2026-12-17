using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using CodeBac.Application.Common;
using CodeBac.Application.Options;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.WebApi.Middleware;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CodeBac.WebApi.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIdentityServices(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<JwtOptions>()
            .Bind(config.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddIdentity<AppUser, IdentityRole<Guid>>(options =>
        {
            options.Password.RequiredLength = 8;
            options.Password.RequireUppercase = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireDigit = true;
            options.Password.RequireNonAlphanumeric = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.SignIn.RequireConfirmedEmail = true;
        })
        .AddEntityFrameworkStores<CodeBacDbContext>()
        .AddDefaultTokenProviders();

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((options, jwtOptionsAccessor) =>
            {
                var jwt = jwtOptionsAccessor.Value;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key))
                };
                options.Events = new JwtBearerEvents
                {
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        await ProblemDetailsWriter.WriteAsync(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            ErrorCodes.Unauthorized,
                            "Authentication is required.");
                    },
                    OnForbidden = async context =>
                    {
                        await ProblemDetailsWriter.WriteAsync(
                            context.HttpContext,
                            StatusCodes.Status403Forbidden,
                            ErrorCodes.Forbidden,
                            "You do not have permission to perform this action.");
                    }
                };
            });

        return services;
    }

    public static IServiceCollection AddAssessmentOptions(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<AssessmentOptions>()
            .Bind(config.GetSection(AssessmentOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }

    public static IServiceCollection AddRunnerOptions(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<RunnerOptions>()
            .Bind(config.GetSection(RunnerOptions.SectionName));

        return services;
    }

    public static IServiceCollection AddIdempotencyOptions(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<IdempotencyOptions>()
            .Bind(config.GetSection(IdempotencyOptions.SectionName));

        return services;
    }

    public static IServiceCollection AddAiServiceOptions(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<AiServiceOptions>()
            .Bind(config.GetSection(AiServiceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }

    public static IServiceCollection AddParentLinkingOptions(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<ParentLinkingOptions>()
            .Bind(config.GetSection(ParentLinkingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<ParentLinkingRateLimiter>();
        services.AddScoped<ParentLinkingRateLimitFilter>();

        return services;
    }

    public static IServiceCollection AddContentManagement(this IServiceCollection services)
    {
        services.AddSingleton<IContentTypeDescriptor, SubjectDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, UnitDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, LessonDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, GlossaryDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, ResourceDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, SummaryDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, QuestionDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, ExerciseDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, QuizDescriptor>();
        services.AddSingleton<IContentTypeDescriptor, MockExamDescriptor>();
        services.AddSingleton<IContentTypeRegistry, ContentTypeRegistry>();

        return services;
    }

    public static IServiceCollection AddSwaggerServices(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();

        return services;
    }

    public static IServiceCollection AddCorsPolicies(this IServiceCollection services, IConfiguration config)
    {
        services.AddCors(options =>
        {
            options.AddPolicy("VercelPolicy", policy =>
            {
                policy.WithOrigins(
                        config.GetSection("Cors:AllowedOrigins").Get<string[]>()
                        ?? ["https://codebac.vercel.app"])
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        });

        return services;
    }

    public static IServiceCollection AddRateLimitingPolicies(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = static (context, ct) =>
            {
                var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    : 60;

                context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

                return new ValueTask(ProblemDetailsWriter.WriteAsync(
                    context.HttpContext,
                    StatusCodes.Status429TooManyRequests,
                    ErrorCodes.RateLimitExceeded,
                    "Too many requests. Please slow down and try again shortly.",
                    extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds },
                    ct: ct));
            };

            // Code execution (spec BE-08): 10 runs/min per student.
            options.AddPolicy("code-run", context =>
            {
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });

            // Community writes (posts/answers/best-answer): 10 per 5 min per student.
            options.AddPolicy("community-write", context =>
            {
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(5),
                    QueueLimit = 0
                });
            });

            // Credential-stuffing protection on password endpoints: 10/min per IP.
            options.AddPolicy("auth-ip", context =>
            {
                var key = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });

            // Anti email-bombing on resend-confirmation (Task 2.6): 5 per 10 min per IP.
            options.AddPolicy("auth-resend", context =>
            {
                var key = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

                return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = 5,
                    Window = TimeSpan.FromMinutes(10),
                    SegmentsPerWindow = 10,
                    QueueLimit = 0
                });
            });
        });

        return services;
    }
}

