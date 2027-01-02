using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using CodeBac.Infrastructure.Http;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Middleware;
using CodeBac.WebApi.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Polly;
using Polly.Timeout;

namespace CodeBac.WebApi.Extensions;

public static class ServiceCollectionExtensions
{
    private const long MaxOutboundResponseBufferBytes = 2 * 1024 * 1024; // 2 MB
    private const int MinInternalSecretLength = 32;

    public static IServiceCollection AddIdentityServices(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<JwtOptions>()
            .Bind(config.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddMemoryCache();
        services.AddSingleton<IUserSessionValidator, UserSessionValidator>();

        // Persist Data Protection keys in PostgreSQL so password-reset and email-confirmation
        // tokens survive container restarts/redeploys.
        services.AddDataProtection()
            .SetApplicationName("CodeBac")
            .PersistKeysToDbContext<CodeBacDbContext>();

        // Limit password-reset / confirmation token lifetime to 1 hour (down from 24h default).
        services.Configure<DataProtectionTokenProviderOptions>(options =>
        {
            options.TokenLifespan = TimeSpan.FromHours(1);
        });

        // Explicitly pin PBKDF2-HMAC-SHA512 (IdentityV3) with >= 100,000 iterations.
        services.Configure<PasswordHasherOptions>(options =>
        {
            options.CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3;
            options.IterationCount = 100_000;
        });

        services.AddIdentity<AppUser, IdentityRole<Guid>>(options =>
        {
            options.User.RequireUniqueEmail = true;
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
                    ClockSkew = TimeSpan.FromSeconds(30),
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key))
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var sub = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                                  ?? context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub);
                        if (!Guid.TryParse(sub, out var userId))
                        {
                            context.Fail("Invalid token subject.");
                            return;
                        }

                        var stamp = context.Principal?.FindFirstValue(TokenService.SecurityStampClaimType);
                        var validator = context.HttpContext.RequestServices.GetRequiredService<IUserSessionValidator>();
                        var isValid = await validator.IsSessionValidAsync(userId, stamp, context.HttpContext.RequestAborted);
                        if (!isValid)
                        {
                            context.Fail("Session has been revoked or account is inactive.");
                        }
                    },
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

    public static IServiceCollection AddForwardedHeadersConfiguration(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;

            var knownProxies = config.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>();
            var knownNetworks = config.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>();

            var configuredAny = false;
            if (knownProxies is { Length: > 0 })
            {
                foreach (var proxy in knownProxies)
                {
                    if (IPAddress.TryParse(proxy, out var ip))
                    {
                        options.KnownProxies.Add(ip);
                        configuredAny = true;
                    }
                }
            }

            if (knownNetworks is { Length: > 0 })
            {
                foreach (var cidr in knownNetworks)
                {
                    var parts = cidr.Split('/', StringSplitOptions.TrimEntries);
                    if (parts.Length == 2 &&
                        IPAddress.TryParse(parts[0], out var prefix) &&
                        int.TryParse(parts[1], out var prefixLen))
                    {
                        options.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, prefixLen));
                        configuredAny = true;
                    }
                }
            }

            // On Render (ASPNETCORE_FORWARDEDHEADERS_ENABLED=true), the single edge proxy
            // connects from a dynamic internal network rather than loopback. Trust only that
            // immediate hop (ForwardLimit = 1) when no explicit proxy CIDR list is provided.
            var trustEdgeProxy = !configuredAny &&
                                 (config.GetValue<bool>("ASPNETCORE_FORWARDEDHEADERS_ENABLED") ||
                                  config.GetValue<bool>("ForwardedHeaders:TrustEdgeProxy"));
            if (trustEdgeProxy)
            {
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            }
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

    public static IServiceCollection AddRunnerOptions(
        this IServiceCollection services,
        IConfiguration config,
        IHostEnvironment env)
    {
        services.AddOptions<RunnerOptions>()
            .Bind(config.GetSection(RunnerOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(opts => ValidateOutboundServiceOptions(opts.BaseUrl, opts.InternalKey, env),
                "In non-Development environments, Runner:BaseUrl must use https:// (or loopback) and Runner:InternalKey must be at least 32 characters when Runner:BaseUrl is set.")
            .ValidateOnStart();

        return services;
    }

    public static IServiceCollection AddResilientHttpClients(this IServiceCollection services)
    {
        services.AddHttpClient<ICodeRunner, CodeRunnerClient>((sp, client) =>
        {
            var opts = sp.GetRequiredService<IOptions<RunnerOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(opts.BaseUrl))
            {
                client.BaseAddress = new Uri(opts.BaseUrl);
            }

            client.MaxResponseContentBufferSize = MaxOutboundResponseBufferBytes;
            // Per-attempt and total deadlines are enforced by the resilience pipeline below.
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            // Never follow 3xx redirects automatically: SocketsHttpHandler does not strip custom
            // headers like X-Internal-Key across hosts.
            AllowAutoRedirect = false
        })
        .AddHttpMessageHandler<CorrelationIdDelegatingHandler>()
        .AddHttpMessageHandler(sp => new InternalKeyDelegatingHandler<RunnerOptions>(
            sp.GetRequiredService<IOptionsMonitor<RunnerOptions>>(),
            o => o.InternalKey))
        .AddResilienceHandler("runner-resilience", (pipeline, context) =>
        {
            var opts = context.ServiceProvider.GetRequiredService<IOptions<RunnerOptions>>().Value;
            ConfigureBoundedHttpResilience(
                pipeline,
                opts.TimeoutSeconds,
                opts.MaxRetryAttempts,
                opts.RetryDelayMs,
                opts.CircuitBreakerMinimumThroughput,
                opts.CircuitBreakerBreakDurationSeconds);
        });

        services.AddHttpClient<IAiService, AiServiceClient>((sp, client) =>
        {
            var opts = sp.GetRequiredService<IOptions<AiServiceOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(opts.BaseUrl))
            {
                client.BaseAddress = new Uri(opts.BaseUrl);
            }

            client.MaxResponseContentBufferSize = MaxOutboundResponseBufferBytes;
            // Per-attempt and total deadlines are enforced by the resilience pipeline below.
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false
        })
        .AddHttpMessageHandler<CorrelationIdDelegatingHandler>()
        .AddHttpMessageHandler(sp => new InternalKeyDelegatingHandler<AiServiceOptions>(
            sp.GetRequiredService<IOptionsMonitor<AiServiceOptions>>(),
            o => o.InternalKey))
        .AddResilienceHandler("ai-resilience", (pipeline, context) =>
        {
            var opts = context.ServiceProvider.GetRequiredService<IOptions<AiServiceOptions>>().Value;
            ConfigureBoundedHttpResilience(
                pipeline,
                opts.TimeoutSeconds,
                opts.MaxRetryAttempts,
                opts.RetryDelayMs,
                opts.CircuitBreakerMinimumThroughput,
                opts.CircuitBreakerBreakDurationSeconds,
                maxPerRequestTimeoutSeconds: Math.Max(opts.TimeoutSeconds, opts.EffectiveQuestionGenerationTimeoutSeconds),
                skipRetryOnNonTransientAi503: true);
        });

        return services;
    }

    private static bool ValidateOutboundServiceOptions(string? baseUrl, string? internalKey, IHostEnvironment env)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return true;
        }

        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (env.IsDevelopment() || env.IsEnvironment("Testing"))
        {
            return true;
        }

        if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(internalKey) && internalKey.Trim().Length >= MinInternalSecretLength;
    }

    private static void ConfigureBoundedHttpResilience(
        ResiliencePipelineBuilder<HttpResponseMessage> pipeline,
        int timeoutSeconds,
        int maxRetryAttempts,
        int retryDelayMs,
        int minimumThroughput,
        int breakDurationSeconds,
        int? maxPerRequestTimeoutSeconds = null,
        bool skipRetryOnNonTransientAi503 = false)
    {
        var defaultAttemptTimeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 300));
        var maxAttemptTimeout = TimeSpan.FromSeconds(Math.Clamp(maxPerRequestTimeoutSeconds ?? timeoutSeconds, 1, 300));
        var retries = Math.Clamp(maxRetryAttempts, 0, 3);
        var retryDelay = TimeSpan.FromMilliseconds(Math.Clamp(retryDelayMs, 10, 5000));
        var totalTimeout = TimeSpan.FromMilliseconds(
            (maxAttemptTimeout.TotalMilliseconds * (retries + 1)) +
            (retryDelay.TotalMilliseconds * retries) +
            1000);

        pipeline.AddTimeout(totalTimeout);

        if (retries > 0)
        {
            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = retries,
                Delay = retryDelay,
                BackoffType = DelayBackoffType.Constant,
                UseJitter = false,
                ShouldHandle = async args =>
                {
                    if (!IsTransientFailure(args.Outcome))
                    {
                        return false;
                    }

                    if (skipRetryOnNonTransientAi503 &&
                        args.Outcome.Result is { StatusCode: HttpStatusCode.ServiceUnavailable } response)
                    {
                        var code = await AiErrorParser.TryExtractDetailCodeAsync(response, args.Context.CancellationToken);
                        return !AiErrorParser.IsNonRetryableCode(code);
                    }

                    return true;
                }
            });
        }

        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            FailureRatio = 0.5,
            MinimumThroughput = Math.Clamp(minimumThroughput, 2, 50),
            SamplingDuration = TimeSpan.FromSeconds(Math.Max(30, defaultAttemptTimeout.TotalSeconds * 2)),
            BreakDuration = TimeSpan.FromSeconds(Math.Clamp(breakDurationSeconds, 1, 300)),
            ShouldHandle = args => ValueTask.FromResult(IsTransientFailure(args.Outcome))
        });

        pipeline.AddTimeout(new TimeoutStrategyOptions
        {
            TimeoutGenerator = args =>
            {
                if (args.Context.Properties.TryGetValue(AiErrorParser.RequestTimeoutKey, out var customTimeout))
                {
                    return ValueTask.FromResult(customTimeout);
                }
                return ValueTask.FromResult(defaultAttemptTimeout);
            }
        });
    }

    private static bool IsTransientFailure(Outcome<HttpResponseMessage> outcome)
    {
        if (outcome.Exception is HttpRequestException or TimeoutRejectedException)
        {
            return true;
        }

        if (outcome.Result is { } response)
        {
            var code = (int)response.StatusCode;
            return code >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout;
        }

        return false;
    }

    public static IServiceCollection AddIdempotencyOptions(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<IdempotencyOptions>()
            .Bind(config.GetSection(IdempotencyOptions.SectionName));

        return services;
    }

    public static IServiceCollection AddAiServiceOptions(
        this IServiceCollection services,
        IConfiguration config,
        IHostEnvironment env)
    {
        services.AddOptions<AiServiceOptions>()
            .Bind(config.GetSection(AiServiceOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(opts => ValidateOutboundServiceOptions(opts.BaseUrl, opts.InternalKey, env),
                "In non-Development environments, AiService:BaseUrl must use https:// (or loopback) and AiService:InternalKey must be at least 32 characters when AiService:BaseUrl is set.")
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
        services.AddSwaggerGen(options =>
        {
            options.OperationFilter<ProblemDetailsOperationFilter>();
        });

        return services;
    }

    public static IServiceCollection AddCorsPolicies(
        this IServiceCollection services,
        IConfiguration config,
        IHostEnvironment env)
    {
        var configured = config.GetSection("Cors:AllowedOrigins").Get<string[]>()
                         ?? ["https://codebac.vercel.app"];

        var origins = new HashSet<string>(
            configured.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim().TrimEnd('/')),
            StringComparer.OrdinalIgnoreCase);

        if (env.IsDevelopment())
        {
            origins.Add("http://localhost:3000");
            origins.Add("http://localhost:5173");
        }

        services.AddCors(options =>
        {
            options.AddPolicy("VercelPolicy", policy =>
            {
                policy.WithOrigins(origins.ToArray())
                    .WithHeaders(
                        "Authorization",
                        "Content-Type",
                        "Accept",
                        "X-Correlation-Id",
                        "Idempotency-Key",
                        "X-Requested-With")
                    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                    .AllowCredentials();
            });
        });

        return services;
    }

    public static IServiceCollection AddRateLimitingPolicies(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(config.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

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

            // Baseline global limiter per authenticated user or client IP.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (context.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                {
                    return RateLimitPartition.GetNoLimiter("health");
                }

                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter($"global:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.GlobalPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.GlobalWindowSeconds),
                    QueueLimit = 0
                });
            });

            // LLM-backed AI endpoints (POST /api/v1/ai/tutor and POST /api/v1/admin/ai/generate-questions): role- and user-partitioned limits.
            options.AddPolicy("ai", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var role = context.User?.FindFirstValue(ClaimTypes.Role)?.Trim().ToLowerInvariant() ?? "anonymous";
                var userKey = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                              ?? context.Connection.RemoteIpAddress?.ToString()
                              ?? "anonymous";
                var partitionKey = $"{role}:{userKey}";
                var permitLimit = role is "admin" or "reviewer"
                    ? rateOptions.AiElevatedPermitLimit
                    : rateOptions.AiStudentPermitLimit;

                return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.AiWindowSeconds),
                    QueueLimit = 0
                });
            });

            // Code execution (spec BE-08): 10 runs/min per student.
            options.AddPolicy("code-run", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.CodeRunPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.CodeRunWindowSeconds),
                    QueueLimit = 0
                });
            });

            // Community writes (posts/answers/best-answer): 10 per 5 min per student.
            options.AddPolicy("community-write", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.CommunityWritePermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.CommunityWriteWindowSeconds),
                    QueueLimit = 0
                });
            });

            // Credential-stuffing protection on password/reset/verify endpoints: 10/min per IP.
            options.AddPolicy("auth-ip", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.AuthIpPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.AuthIpWindowSeconds),
                    QueueLimit = 0
                });
            });

            // Anti account-spam on registration endpoints: 10 per 10 min per IP.
            options.AddPolicy("auth-register", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

                return RateLimitPartition.GetSlidingWindowLimiter($"reg:{key}", _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.AuthRegisterPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.AuthRegisterWindowSeconds),
                    SegmentsPerWindow = 10,
                    QueueLimit = 0
                });
            });

            // Anti email-bombing on resend-confirmation (Task 2.6): 5 per 10 min per IP.
            options.AddPolicy("auth-resend", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

                return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.AuthResendPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.AuthResendWindowSeconds),
                    SegmentsPerWindow = 10,
                    QueueLimit = 0
                });
            });

            // Authenticated password change protection: 5 per 10 min per user.
            options.AddPolicy("auth-change-password", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter($"chpwd:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.AuthResendPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.AuthResendWindowSeconds),
                    QueueLimit = 0
                });
            });

            // Refresh / logout session management: 30/min per IP.
            options.AddPolicy("auth-session", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter($"sess:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.AuthSessionPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.AuthSessionWindowSeconds),
                    QueueLimit = 0
                });
            });

            // Multi-table ILIKE search, glossary, and leaderboard aggregations: 60/min per user/IP.
            options.AddPolicy("read-heavy", context =>
            {
                var rateOptions = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                var key = context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? context.Connection.RemoteIpAddress?.ToString()
                          ?? "anonymous";

                return RateLimitPartition.GetFixedWindowLimiter($"read:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateOptions.ReadHeavyPermitLimit,
                    Window = TimeSpan.FromSeconds(rateOptions.ReadHeavyWindowSeconds),
                    QueueLimit = 0
                });
            });
        });

        return services;
    }
}
