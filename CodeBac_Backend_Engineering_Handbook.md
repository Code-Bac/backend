# CodeBac — Solo Backend Engineering Playbook & Master Handbook

> **Document Identifier:** `CB-BACKEND-PLAYBOOK-V1.0`  
> **Role:** Solo Backend Software Engineer & Technical Architect  
> **Target System:** ASP.NET Core Web API (C# .NET 10) · PostgreSQL 16 (Neon) · EF Core · FastAPI Proxy · Code Runner Proxy  
> **Primary References:** `CodeBac_Project_Specification_V4_Final.md` & `CodeBac_Software_Requirements_Specification_SRS.md`  
> **Effective Dates:** Academic Year 2026 / 2027  

---

## 🧭 The Solo Backend Developer's Manifesto

You are the single backend engineer on a 10-person graduation team. You hold the architectural backbone of CodeBac. If the backend fails or slows down, the Frontend (2 devs), AI team (5 devs), and Content/QA teams stall.

To survive and deliver an approval-ready project with top academic honors, live by these **6 Commandments**:

1. **Do NOT Over-Engineer (EF Core is Your Repository):**  
   Do not write a generic `IRepository<T>` or `IUnitOfWork`. `DbContext` *is* already a repository and unit of work. Inject `CodeBacDbContext` directly into your business services. This cuts your boilerplate in half.
2. **Defend Your Boundaries (Make Other Teams Work for You):**  
   - The AI team (5 people!) must provide clean, tested FastAPI endpoints with Pydantic DTOs. You only call them via `HttpClient`.
   - The Frontend team (2 people) must write their own TypeScript types matching your DTOs and test your endpoints via Swagger before filing bugs.
   - The Content team (1 person) must supply seed data in clean JSON/CSV format.
   - The QA specialist (1 person) must write automated Postman collections and run regression suites.
3. **Lean on Database Transactions for State & Quotas:**  
   Rules like "max 5 submissions", "max 3 quiz attempts", and "points awarded once" are solved in 10 lines of code using an ACID transaction (`using var tx = await context.Database.BeginTransactionAsync()`).
4. **Fail Fast with RFC 7807 Problem Details:**  
   Never invent ad-hoc error formats. Every validation, business conflict, or upstream service failure returns standard RFC 7807 Problem Details.
5. **Decouple the Code Runner:**  
   The execution sandbox engine is **deferred by decision**. Build against the `ICodeRunner` interface with a local/mock runner first. Do not waste weeks building Docker sandboxes until core APIs work.
6. **Protect Against Render Free Cold Starts:**  
   Render Free spins down after 15 minutes of inactivity. Design frontend error handling to expect 50s delays on the first wake-up, or configure scheduled health pings.

---

## 📑 Table of Contents

1. [Tech Stack & Architecture Blueprint](#1-tech-stack--architecture-blueprint)
2. [Project Solution Structure (.NET 10)](#2-project-solution-structure-net-10)
3. [Program.cs Master Bootstrap Configuration](#3-programcs-master-bootstrap-configuration)
4. [Database & EF Core Survival Sheet](#4-database--ef-core-survival-sheet)
   - 4.1 [PostgreSQL on Neon & Connection Strings](#41-postgresql-on-neon--connection-strings)
   - 4.2 [Custom PostgreSQL Enums Mapping](#42-custom-postgresql-enums-mapping)
   - 4.3 [Global Soft-Delete Query Filters](#43-global-soft-delete-query-filters)
   - 4.4 [The 12 Schema Consistency Rules (V4 Workarounds)](#44-the-12-schema-consistency-rules-v4-workarounds)
   - 4.5 [The Golden Transaction Pattern](#45-the-golden-transaction-pattern)
5. [Authentication, Identity & Security Engine](#5-authentication-identity--security-engine)
   - 5.1 [ASP.NET Core Identity Setup](#51-aspnet-core-identity-setup)
   - 5.2 [JWT Access Token & Claims Setup](#52-jwt-access-token--claims-setup)
   - 5.3 [Refresh Token Rotation & HttpOnly Cookie Flow](#53-refresh-token-rotation--httponly-cookie-flow)
   - 5.4 [Parent Linking Code Atomic Engine](#54-parent-linking-code-atomic-engine)
   - 5.5 [RBAC & Object Ownership (Preventing ID Probing)](#55-rbac--object-ownership-preventing-id-probing)
6. [Complete REST API Catalog & Implementation Guide](#6-complete-rest-api-catalog--implementation-guide)
   - 6.1 [API Conventions & RFC 7807 Error Catalog](#61-api-conventions--rfc-7807-error-catalog)
   - 6.2 [Endpoints Implementation Matrix (All 16 Modules)](#62-endpoints-implementation-matrix-all-16-modules)
7. [Core Business Logic Implementation Engines](#7-core-business-logic-implementation-engines)
   - 7.1 [Coding Exercise Submission & Evaluation Engine (5 Attempts)](#71-coding-exercise-submission--evaluation-engine-5-attempts)
   - 7.2 [Socratic Progressive Hint Engine (2 Hints Max)](#72-socratic-progressive-hint-engine-2-hints-max)
   - 7.3 [Quiz & Mock Exam Engine (3 Attempts + Score Policies)](#73-quiz--mock-exam-engine-3-attempts--score-policies)
   - 7.4 [Weak-Topic SQL Diagnostic Aggregator (>40% Error Rate)](#74-weak-topic-sql-diagnostic-aggregator-40-error-rate)
   - 7.5 [Gamification Engine (Points, Badges, Cairo Streaks, Leaderboards)](#75-gamification-engine-points-badges-cairo-streaks-leaderboards)
   - 7.6 [Content Revisions & Reviewer Approval Workflow](#76-content-revisions--reviewer-approval-workflow)
8. [External Integrations & Microservice Proxies](#8-external-integrations--microservice-proxies)
   - 8.1 [FastAPI AI Service Client (`X-Internal-Key` + Polly)](#81-fastapi-ai-service-client-x-internal-key--polly)
   - 8.2 [Code Runner Proxy (`ICodeRunner`)](#82-code-runner-proxy-icoderunner)
   - 8.3 [Transactional Email Service (Resend/Brevo)](#83-transactional-email-service-resendbrevo)
9. [Sprint-by-Sprint Execution Roadmap (Tasks BE-01 to BE-18)](#9-sprint-by-sprint-execution-roadmap-tasks-be-01-to-be-18)
10. [Essential EF Core & CLI Cheat Sheet](#10-essential-ef-core--cli-cheat-sheet)

---

## 1. Tech Stack & Architecture Blueprint

```text
+------------------------------------------------------------------------------------+
|                                    CLIENT TIER                                     |
|                      React 18 SPA (Hosted on Vercel Global Edge)                   |
+-----------------------------------------+------------------------------------------+
                                          | HTTPS / REST JSON (/api/v1/*)
                                          | Cookie: refreshToken (HttpOnly, Secure)
                                          v
+------------------------------------------------------------------------------------+
|                             APPLICATION BACKEND TIER                               |
|                 ASP.NET Core Web API (C# .NET 10 on Render Cloud)                  |
|                                                                                    |
|  [Middleware Pipeline]                                                             |
|   ├── Serilog Structured Logging & X-Correlation-Id Injection                      |
|   ├── Global Exception Handler (RFC 7807 Problem Details)                          |
|   ├── CORS Policy (Restricted to Vercel Domains)                                   |
|   ├── ASP.NET Core Rate Limiter (Stricter on /auth/*, /code/run)                   |
|   ├── Authentication Middleware (JWT Bearer Token Validation)                      |
|   └── Authorization Middleware (RBAC: Student, Parent, Admin, Reviewer)            |
|                                                                                    |
|  [Business Engines]                                                                |
|   ├── AuthService & Identity Manager        ├── ExerciseGradingEngine (5 attempts) |
|   ├── Curriculum & LessonService           ├── QuizEngine (3 attempts, policy)     |
|   ├── GamificationEngine (Points/Streaks)  ├── WeakTopicCalculator (>40% error)   |
|   └── ContentRevisionManager (JSON diffs)  └── Polly Circuit Breakers & Fallbacks  |
|                                                                                    |
|  [Data Access Layer]                                                               |
|   └── Entity Framework Core 10 with Npgsql.EntityFrameworkCore.PostgreSQL           |
|        ├── Global Query Filters (is_deleted = false)                               |
|        └── Direct DbContext Injections (Zero redundant generic repositories)       |
+---------------------+-----------------------------------+--------------------------+
                      | SQL (TCP 5432, SSL Require)       | Internal HTTP (X-Internal-Key)
                      v                                   v
+-----------------------------------------+     +------------------------------------+
|                DATA TIER                |     |        AI MICROSERVICE TIER        |
|     Neon Serverless PostgreSQL 16       |     |         FastAPI (Python 3.11)      |
|  - 37 Relational Tables (Schema V3)     |     |  - pgvector RAG Chunk Retrieval    |
|  - pgvector (768-dim embeddings)        |     |  - Socratic Prompt Guardrails      |
|  - Infrastructure (refresh_tokens)      |     |  - LlmClient Model Adapter         |
+-----------------------------------------+     +------------------------------------+
```

---

## 2. Project Solution Structure (.NET 10)

Create your solution with strict separation of concerns using Clean Architecture:

```text
CodeBac.Backend/
├── CodeBac.sln
├── src/
│   ├── CodeBac.Domain/                  # Core entities, custom enums, domain rules
│   │   ├── Enums/                       # UserRole, ProgressStatus, BadgeLevel, RevisionStatus, etc.
│   │   ├── Entities/                    # 37 relational entities (User, Lesson, Exercise, etc.)
│   │   └── Common/                      # BaseEntity, ISoftDeletable
│   │
│   ├── CodeBac.Application/             # Business logic, DTOs, service interfaces
│   │   ├── Common/                      # Result<T>, PagedResult<T>, ProblemDetailsException
│   │   ├── DTOs/                        # Request/Response contracts (Auth, Exercise, Quiz, etc.)
│   │   ├── Interfaces/                  # ICodeBacDbContext, ICodeRunner, IAiServiceClient, IAuthService
│   │   ├── Services/                    # AuthService, ExerciseService, QuizService, GamificationService
│   │   └── Validators/                  # FluentValidation validators
│   │
│   ├── CodeBac.Infrastructure/          # DB context, Identity, external service clients
│   │   ├── Persistence/                 # CodeBacDbContext, EntityConfigurations, Migrations
│   │   ├── Identity/                    # AppUser, IdentityService, TokenService
│   │   ├── Services/                    # CodeRunnerClient, AiServiceClient, EmailSenderService
│   │   └── BackgroundJobs/              # MockExamExpirationWorker
│   │
│   └── CodeBac.WebApi/                  # HTTP Entry point, controllers, middleware
│       ├── Controllers/                 # AuthController, LessonsController, ExercisesController, etc.
│       ├── Middleware/                  # ExceptionHandlingMiddleware, CorrelationIdMiddleware
│       ├── Extensions/                  # ServiceCollectionExtensions
│       ├── appsettings.json             # DB connection, JWT secrets, Internal keys
│       └── Program.cs                   # Application bootstrapping
│
└── tests/
    ├── CodeBac.Domain.Tests/            # Unit tests for scoring, streak calculation
    └── CodeBac.IntegrationTests/        # WebApplicationFactory + Testcontainers tests
```

---

## 3. Program.cs Master Bootstrap Configuration

Here is your master `Program.cs` blueprint configured with everything specified in V4 Final:

```csharp
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Middleware;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Npgsql;
using Polly;
using Polly.Extensions.Http;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// 1. Structured Logging (Serilog)
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .CreateLogger();
builder.Host.UseSerilog();

// 2. Database & EF Core with Custom Enums
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString);
// Map PostgreSQL custom enums
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.UserRole>("user_role");
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.GenderType>("gender_type");
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.SummaryScope>("summary_scope");
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.ProgressStatus>("progress_status");
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.BadgeLevel>("badge_level");
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.RevisionStatus>("revision_status");
dataSourceBuilder.MapEnum<CodeBac.Domain.Enums.ReviewDecision>("review_decision");
var dataSource = dataSourceBuilder.Build();

builder.Services.AddDbContext<CodeBacDbContext>(options =>
    options.UseNpgsql(dataSource));

// 3. ASP.NET Core Identity
builder.Services.AddIdentityCore<AppUser>(options =>
{
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequiredLength = 8;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.SignIn.RequireConfirmedEmail = true;
})
.AddRoles<IdentityRole<Guid>>()
.AddEntityFrameworkStores<CodeBacDbContext>()
.AddDefaultTokenProviders();

// 4. JWT Authentication
var jwtSettings = builder.Configuration.GetSection("Jwt");
var secretKey = Encoding.UTF8.GetBytes(jwtSettings["Secret"]!);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.RequireHttpsMetadata = true;
        options.SaveToken = true;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings["Issuer"],
            ValidAudience = jwtSettings["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(secretKey),
            ClockSkew = TimeSpan.Zero // Exact 30 min expiration
        };
    });

builder.Services.AddAuthorization();

// 5. Rate Limiter (Stricter on /auth, /code/run, /ai)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("auth-limit", opt =>
    {
        opt.PermitLimit = 5;
        opt.Window = TimeSpan.FromMinutes(1);
    });
    options.AddFixedWindowLimiter("code-run-limit", opt =>
    {
        opt.PermitLimit = 10;
        opt.Window = TimeSpan.FromMinutes(1);
    });
});

// 6. Resilient HTTP Clients (Polly for AI Service & Code Runner)
builder.Services.AddHttpClient<IAiServiceClient, AiServiceClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["AiService:BaseUrl"]!);
    client.DefaultRequestHeaders.Add("X-Internal-Key", builder.Configuration["AiService:InternalKey"]);
    client.Timeout = TimeSpan.FromSeconds(10); // SLA < 10.0s
})
.AddTransientHttpErrorPolicy(policy => policy.WaitAndRetryAsync(2, _ => TimeSpan.FromMilliseconds(500)))
.AddTransientHttpErrorPolicy(policy => policy.CircuitBreakerAsync(3, TimeSpan.FromSeconds(30)));

builder.Services.AddHttpClient<ICodeRunner, CodeRunnerClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["CodeRunner:BaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
});

// 7. CORS Configuration (Restricted to Vercel Frontend)
builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendCors", policy =>
    {
        policy.WithOrigins(builder.Configuration.GetSection("AllowedOrigins").Get<string[]>()!)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials(); // Crucial for refresh token cookies
    });
});

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Pipeline Configuration
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>(); // RFC 7807 handler

app.UseSwagger();
app.UseSwaggerUI();

app.UseCors("FrontendCors");
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
```

---

## 4. Database & EF Core Survival Sheet

### 4.1 PostgreSQL on Neon & Connection Strings
Neon requires SSL. Ensure your `appsettings.json` has:
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=ep-xyz.eu-central-1.aws.neon.tech;Database=codebac;Username=codebac_owner;Password=YOUR_SECRET;SslMode=Require;TrustServerCertificate=true;"
  }
}
```

### 4.2 Custom PostgreSQL Enums Mapping
In `CodeBac.Domain/Enums/`, declare all enums exactly matching PostgreSQL Schema V3:
```csharp
namespace CodeBac.Domain.Enums;

public enum UserRole { student, parent, admin, reviewer }
public enum GenderType { male, female }
public enum SummaryScope { lesson, unit }
public enum ProgressStatus { not_started, in_progress, completed }
public enum BadgeLevel { bronze, silver, gold, platinum }
public enum RevisionStatus { draft, pending_review, approved, rejected }
public enum ReviewDecision { approved, rejected, needs_revision }
```

### 4.3 Global Soft-Delete Query Filters
In `CodeBacDbContext.cs`, automatically filter soft-deleted content entities so you never write `where !is_deleted` manually:
```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);

    // Apply global query filter to all ISoftDeletable entities
    modelBuilder.Entity<Subject>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<Unit>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<Lesson>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<LearningResource>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<GlossaryTerm>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<Summary>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<Exercise>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<Question>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<Quiz>().HasQueryFilter(e => !e.IsDeleted);
    modelBuilder.Entity<MockExam>().HasQueryFilter(e => !e.IsDeleted);
}
```

### 4.4 The 12 Schema Consistency Rules (V4 Workarounds)
Do NOT modify ERD V3 or Schema V3. Implement these confirmed application-level defaults:

| # | Observation | Code Implementation Rule |
| :-: | :--- | :--- |
| **1** | `ai_feedback` in Schema but not ERD | Treat Schema V3 as truth: `ExerciseSubmission` contains string property `AiFeedback`. |
| **2** | No `attempt_number` column | Calculate at runtime: `var attemptNo = await db.QuizAttempts.CountAsync(a => a.StudentId == id && a.QuizId == quizId) + 1;` |
| **3** | Solved/Attempted state not stored | Derive state dynamically: `Solved` if any submission has `IsCorrect == true`; `Attempted` if count $\ge 5$ and 0 correct; else `InProgress`. |
| **4** | `POINTS_TRANSACTIONS` lacks FKs | Store structured text in `reason`: e.g. `$"lesson:{lessonId}"` or `$"exercise:{exerciseId}"`. Check existence before inserting to guarantee once-per-item rule! |
| **5** | `USERS` lacks ban reason/type | Administrative ban sets `user.IsActive = false` and `LockoutEnd = DateTimeOffset.MaxValue`. Read last login from `STREAKS.last_login_date`. |
| **6** | No `display_name` on profile | Display `User.FullName` on leaderboards. Filter out users where `StudentProfile.LeaderboardOptIn == false`. |
| **7** | `AI_INTERACTIONS` has no session ID | Treat interactions as a continuous sequence per student, filtered optionally by `lesson_id`. |
| **8** | Community lacks soft delete | Admin deletion executes `db.CommunityPosts.Remove(post);` (hard delete cascades to answers). |
| **9** | Hints table vs AI hints | Query `HINTS` table first. If none exist, call FastAPI `/internal/v1/hint`. |
| **10**| `EXERCISES` lacks language column | Read allowed languages from configuration (`GET /api/v1/code/languages`). Default is `"python"`. |
| **11**| `QUIZZES.max_attempts` is nullable | Content team sets 3; backend defaults `quiz.MaxAttempts ?? 3`. |
| **12**| `refresh_tokens` & `knowledge_chunks` | Keep `refresh_tokens` in a separate EF Core migration namespace outside the 37 domain tables. |

### 4.5 The Golden Transaction Pattern
Whenever mutating points, attempts, or progress, always wrap execution in an isolated transaction:
```csharp
public async Task<SubmitResultDto> SubmitExerciseAsync(Guid studentId, Guid exerciseId, string code)
{
    using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    try
    {
        // 1. Lock and count previous submissions
        var submissionCount = await _context.ExerciseSubmissions
            .CountAsync(s => s.StudentId == studentId && s.ExerciseId == exerciseId);

        if (submissionCount >= 5)
            throw new ProblemDetailsException(409, "SUBMISSION_LIMIT_REACHED", "Maximum 5 submissions reached.");

        // 2. Evaluate code with CodeRunner
        var runResult = await _codeRunner.ExecuteAsync(new RunRequest("python", code, ""));
        bool isCorrect = CheckOutputs(runResult);

        // 3. Record submission
        var submission = new ExerciseSubmission
        {
            SubmissionId = Guid.NewGuid(),
            StudentId = studentId,
            ExerciseId = exerciseId,
            SubmittedCode = code,
            IsCorrect = isCorrect,
            SubmittedAt = DateTime.UtcNow
        };
        _context.ExerciseSubmissions.Add(submission);

        // 4. Award points once if solved
        int pointsAwarded = 0;
        if (isCorrect)
        {
            string reason = $"exercise:{exerciseId}";
            bool alreadyAwarded = await _context.PointsTransactions
                .AnyAsync(p => p.StudentId == studentId && p.Reason == reason);

            if (!alreadyAwarded)
            {
                _context.PointsTransactions.Add(new PointsTransaction
                {
                    TransactionId = Guid.NewGuid(),
                    StudentId = studentId,
                    Points = 20,
                    Reason = reason,
                    CreatedAt = DateTime.UtcNow
                });
                var profile = await _context.StudentProfiles.FindAsync(studentId);
                profile!.TotalPoints += 20;
                pointsAwarded = 20;
            }
        }

        await _context.SaveChangesAsync();
        await tx.CommitAsync();

        return new SubmitResultDto(submission.SubmissionId, submissionCount + 1, isCorrect, pointsAwarded);
    }
    catch
    {
        await tx.RollbackAsync();
        throw;
    }
}
```

---

## 5. Authentication, Identity & Security Engine

### 5.1 ASP.NET Core Identity Setup
Extend `IdentityUser<Guid>` to create `AppUser`:
```csharp
public class AppUser : IdentityUser<Guid>
{
    public string FullName { get; set; } = string.Empty;
    public GenderType? Gender { get; set; }
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

### 5.2 JWT Access Token & Claims Setup
Issue access tokens with standard claims (`sub`, `role`, `name`, `email`):
```csharp
public string GenerateAccessToken(AppUser user)
{
    var tokenHandler = new JwtSecurityTokenHandler();
    var key = Encoding.UTF8.GetBytes(_config["Jwt:Secret"]!);
    var claims = new List<Claim>
    {
        new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
        new(JwtRegisteredClaimNames.Email, user.Email!),
        new(JwtRegisteredClaimNames.Name, user.FullName),
        new(ClaimTypes.Role, user.Role.ToString())
    };

    var tokenDescriptor = new SecurityTokenDescriptor
    {
        Subject = new ClaimsIdentity(claims),
        Expires = DateTime.UtcNow.AddMinutes(30),
        Issuer = _config["Jwt:Issuer"],
        Audience = _config["Jwt:Audience"],
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
    };

    return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
}
```

### 5.3 Refresh Token Rotation & HttpOnly Cookie Flow
Rotate refresh tokens on **every refresh** to prevent replay attacks:
```csharp
[HttpPost("refresh")]
public async Task<IActionResult> RefreshToken()
{
    if (!Request.Cookies.TryGetValue("refreshToken", out var rawToken))
        return Unauthorized();

    var tokenHash = HashToken(rawToken);
    var storedToken = await _context.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash);

    if (storedToken == null || storedToken.IsRevoked || storedToken.ExpiresAt <= DateTime.UtcNow)
        return Unauthorized();

    // Invalidate old token (Rotation)
    storedToken.IsRevoked = true;

    // Issue new pair
    var user = await _userManager.FindByIdAsync(storedToken.UserId.ToString());
    var newAccessToken = _tokenService.GenerateAccessToken(user!);
    var newRefreshToken = _tokenService.GenerateAndSaveRefreshToken(user!.Id);

    await _context.SaveChangesAsync();
    SetRefreshTokenCookie(newRefreshToken);

    return Ok(new { accessToken = newAccessToken, expiresIn = 1800 });
}

private void SetRefreshTokenCookie(string token)
{
    Response.Cookies.Append("refreshToken", token, new CookieOptions
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.None, // Cross-domain (Vercel -> Render)
        Expires = DateTime.UtcNow.AddDays(7),
        Path = "/api/v1/auth"
    });
}
```

### 5.4 Parent Linking Code Atomic Engine
When a student registers, auto-generate their linking code:
```csharp
public async Task<string> GenerateParentLinkingCodeAsync(Guid studentId)
{
    var code = GenerateRandomAlphanumeric(8); // e.g., "BAC-9482"
    var linkingCode = new ParentLinkingCode
    {
        CodeId = Guid.NewGuid(),
        StudentId = studentId,
        Code = code,
        IsUsed = false,
        CreatedAt = DateTime.UtcNow
    };
    _context.ParentLinkingCodes.Add(linkingCode);
    await _context.SaveChangesAsync();
    return code;
}
```

When a parent registers with code:
```csharp
[HttpPost("register/parent")]
public async Task<IActionResult> RegisterParent([FromBody] ParentRegisterDto dto)
{
    using var tx = await _context.Database.BeginTransactionAsync();
    var codeRecord = await _context.ParentLinkingCodes
        .FirstOrDefaultAsync(c => c.Code == dto.LinkingCode && !c.IsUsed);

    if (codeRecord == null)
        return BadRequest(new ProblemDetails { Title = "Invalid or consumed linking code." });

    // Create Parent User
    var parentUser = new AppUser { FullName = dto.FullName, Email = dto.Email, Role = UserRole.parent };
    var result = await _userManager.CreateAsync(parentUser, dto.Password);
    if (!result.Succeeded) return BadRequest(result.Errors);

    // Link Parent to Student
    _context.ParentStudentRelationships.Add(new ParentStudentRelationship
    {
        RelationshipId = Guid.NewGuid(),
        ParentId = parentUser.Id,
        StudentId = codeRecord.StudentId,
        CreatedAt = DateTime.UtcNow
    });

    // Mark code as used (single-use)
    codeRecord.IsUsed = true;
    codeRecord.UsedAt = DateTime.UtcNow;

    await _context.SaveChangesAsync();
    await tx.CommitAsync();

    return StatusCode(201, new { message = "Parent registered successfully." });
}
```

### 5.5 RBAC & Object Ownership (Preventing ID Probing)
Never return `403 Forbidden` when a student or parent probes another user's progress. Return `404 Not Found`:
```csharp
[HttpGet("parent/students/{studentId}/progress")]
[Authorize(Roles = "parent")]
public async Task<IActionResult> GetStudentProgress(Guid studentId)
{
    var parentId = User.GetUserId();
    bool isLinked = await _context.ParentStudentRelationships
        .AnyAsync(r => r.ParentId == parentId && r.StudentId == studentId);

    // Return 404, NOT 403, so attackers cannot probe valid student IDs
    if (!isLinked) return NotFound();

    var progress = await _progressService.GetProgressSummaryAsync(studentId);
    return Ok(progress);
}
```

---

## 6. Complete REST API Catalog & Implementation Guide

### 6.1 API Conventions & RFC 7807 Error Catalog
- Base Path: `/api/v1`
- Naming: Kebab-case URLs (`/api/v1/mock-exams`), camelCase JSON properties.
- Dates: ISO 8601 UTC (`2026-11-06T18:00:00Z`).
- Headers: `X-Correlation-Id` on every response; `Authorization: Bearer <jwt>` on protected routes.

#### Standard Error Response Format
```json
{
  "type": "https://codebac.org/errors/submission-limit-reached",
  "title": "Submission Limit Reached",
  "status": 409,
  "code": "SUBMISSION_LIMIT_REACHED",
  "detail": "You have exhausted all 5 submissions for this exercise.",
  "errors": {},
  "correlationId": "f47ac10b-58cc-4372-a567-0e02b2c3d479"
}
```

#### Complete Error Code Reference
| HTTP Status | Error Code | Trigger Condition |
| :---: | :--- | :--- |
| `400` | `VALIDATION_FAILED` | Input validation failed on DTO fields. |
| `400` | `INVALID_LINK_CODE` | Parent linking code is invalid or already used. |
| `401` | `INVALID_CREDENTIALS` | Incorrect email or password. |
| `403` | `EMAIL_NOT_VERIFIED` | Account has not verified email address. |
| `403` | `ACCOUNT_SUSPENDED` | `is_active == false` (banned or suspended). |
| `404` | `RESOURCE_NOT_FOUND` | Item not found or belongs to another user. |
| `409` | `EMAIL_ALREADY_REGISTERED` | Email conflict on registration. |
| `409` | `SUBMISSION_LIMIT_REACHED` | Student attempted 6th submission on exercise. |
| `409` | `HINT_LIMIT_REACHED` | Student attempted 3rd hint on exercise. |
| `409` | `ATTEMPT_LIMIT_REACHED` | Student attempted 4th attempt on quiz or mock exam. |
| `409` | `ATTEMPT_EXPIRED` | Mock exam submitted after duration timer expired. |
| `429` | `ACCOUNT_LOCKED` | 5 consecutive failed logins. |
| `503` | `AI_UNAVAILABLE` | FastAPI service down or circuit breaker tripped. |
| `503` | `RUNNER_UNAVAILABLE` | Code execution service down or timed out. |

---

### 6.2 Endpoints Implementation Matrix (All 16 Modules)

```text
=======================================================================================================
MODULE 1: AUTHENTICATION (/api/v1/auth)
=======================================================================================================
POST   /auth/register/student        Public   Body: StudentRegisterDto        -> 201 Created
POST   /auth/register/parent         Public   Body: ParentRegisterDto         -> 201 Created
POST   /auth/login                   Public   Body: LoginDto                  -> 200 { accessToken, user, streak }
POST   /auth/refresh                 Public   Cookie: refreshToken            -> 200 { accessToken }
POST   /auth/logout                  Auth     Revokes refresh token           -> 204 No Content
POST   /auth/forgot-password         Public   Body: { email }                 -> 204 No Content (No enum leak)
POST   /auth/reset-password          Public   Body: { token, newPassword }    -> 200 OK

=======================================================================================================
MODULE 2: USERS (/api/v1/users)
=======================================================================================================
GET    /users/me                     Auth     Current profile & role          -> 200 UserProfileDto
PUT    /users/profile                Auth     Body: UpdateProfileDto          -> 200 OK
GET    /users/me/linking-code        Student  Show student's linking code     -> 200 { code, isUsed }
DELETE /users/me                     Auth     Account anonymization           -> 204 No Content

=======================================================================================================
MODULE 3: CURRICULUM (/api/v1/subjects, /api/v1/units)
=======================================================================================================
GET    /subjects                     Auth     All textbooks + progress        -> 200 List<SubjectDto>
GET    /subjects/{id}/units          Auth     Units with lessons list         -> 200 List<UnitDto>

=======================================================================================================
MODULE 4: LESSONS (/api/v1/lessons)
=======================================================================================================
GET    /lessons/{id}                 Auth     Lesson Markdown, video, summary -> 200 LessonDetailDto
PATCH  /lessons/{id}/progress        Student  Body: { status, percent }       -> 200 ProgressResultDto

=======================================================================================================
MODULE 5: GLOSSARY (/api/v1/glossary)
=======================================================================================================
GET    /glossary                     Auth     Params: ?page=1&search=term     -> 200 PagedResult<GlossaryTermDto>

=======================================================================================================
MODULE 6: CODE RUNNER (/api/v1/code)
=======================================================================================================
POST   /code/run                     Student  Body: { language, source, stdin}-> 200 { stdout, stderr, timeMs }
GET    /code/languages               Auth     Returns configured languages    -> 200 ["python"]

=======================================================================================================
MODULE 7: EXERCISES (/api/v1/exercises)
=======================================================================================================
GET    /exercises/{id}               Student  Exercise statement & starter    -> 200 ExerciseDto
POST   /exercises/{id}/submit        Student  Body: { language, sourceCode }  -> 201 SubmissionResultDto
GET    /exercises/{id}/solution      Student  Locked until Solved or 5 fails  -> 200 { solutionCode }
POST   /exercises/{id}/hints         Student  Returns next hint (max 2)       -> 200 { hintNumber, content }

=======================================================================================================
MODULE 8: QUIZZES (/api/v1/quizzes)
=======================================================================================================
GET    /quizzes/{id}                 Student  Questions with shuffled options -> 200 QuizQuestionsDto
POST   /quizzes/{id}/start           Student  Validates < 3 attempts          -> 201 { attemptId, attemptNo }
POST   /quizzes/{id}/submit          Student  Body: { attemptId, answers[] }  -> 200 QuizResultDto

=======================================================================================================
MODULE 9: MOCK EXAMS (/api/v1/mock-exams)
=======================================================================================================
GET    /mock-exams                   Student  List of timed mock exams        -> 200 List<MockExamDto>
POST   /mock-exams/{id}/start        Student  Validates < 3 attempts + timer  -> 201 { attemptId, durationMin }
POST   /mock-exams/{id}/submit       Student  Evaluates within time limit     -> 200 ExamResultDto

=======================================================================================================
MODULE 10: PROGRESS & ANALYTICS (/api/v1/progress)
=======================================================================================================
GET    /progress/summary             Student  Overall progress percentage     -> 200 ProgressSummaryDto
GET    /progress/weak-topics         Student  Topics with error rate > 40%    -> 200 List<WeakTopicDto>
GET    /users/me/dashboard           Student  Aggregated dashboard payload    -> 200 StudentDashboardDto

=======================================================================================================
MODULE 11: AI TUTOR (/api/v1/ai)
=======================================================================================================
POST   /ai/tutor                     Student  Body: { message, lessonId? }    -> 200 { answer, sources[] }

=======================================================================================================
MODULE 12: GAMIFICATION (/api/v1/gamification)
=======================================================================================================
GET    /gamification/points          Student  Ledger history of transactions  -> 200 List<PointTransactionDto>
GET    /gamification/badges          Student  Earned and milestone badges     -> 200 BadgeProgressDto
GET    /gamification/leaderboard     Student  Params: ?type=alltime|weekly    -> 200 LeaderboardDto

=======================================================================================================
MODULE 13: COMMUNITY (/api/v1/community)
=======================================================================================================
GET    /community/posts              Auth     Params: ?lessonId=uuid          -> 200 List<PostSummaryDto>
POST   /community/posts              Student  Body: { title, content, lesson} -> 201 PostDto
POST   /community/posts/{id}/answers Student  Body: { content }               -> 201 AnswerDto
PATCH  /community/answers/{id}/best  Student  Mark verified best answer       -> 200 OK

=======================================================================================================
MODULE 14: PARENT PORTAL (/api/v1/parent)
=======================================================================================================
GET    /parent/students              Parent   List of linked students         -> 200 List<LinkedStudentDto>
GET    /parent/students/{id}/progressParent   Read-only progress summary      -> 200 StudentProgressDto

=======================================================================================================
MODULE 15: ADMIN (/api/v1/admin)
=======================================================================================================
GET    /admin/users                  Admin    List all users with pagination  -> 200 PagedResult<UserDto>
PATCH  /admin/users/{id}/status      Admin    Suspend or activate user        -> 200 OK
DELETE /admin/community/posts/{id}   Admin    Hard delete violating post      -> 204 No Content
POST   /admin/ai/generate-questions  Admin    Draft questions to revisions    -> 202 Accepted

=======================================================================================================
MODULE 16: CONTENT REVIEW (/api/v1/review)
=======================================================================================================
GET    /review/revisions             Reviewer Pending revisions list          -> 200 List<RevisionSummaryDto>
GET    /review/revisions/{id}        Reviewer JSON snapshot content diff      -> 200 RevisionDetailDto
POST   /review/revisions/{id}/approve Reviewer Publishes revision to tables   -> 200 OK
POST   /review/revisions/{id}/reject  Reviewer Body: { comment }              -> 200 OK
```

---

## 7. Core Business Logic Implementation Engines

### 7.1 Coding Exercise Submission & Evaluation Engine (5 Attempts)
- **Max Attempts:** 5. Handled via `COUNT(*)` in an ACID transaction.
- **Terminal States:**
  - `Solved`: At least 1 submission passed 100% of test cases. Awards 20 points once.
  - `Attempted`: 5 failed submissions recorded. Awards 0 points.
- **Reference Solution Unlock Rule:**
  ```csharp
  public async Task<string> GetSolutionCodeAsync(Guid studentId, Guid exerciseId)
  {
      var submissions = await _context.ExerciseSubmissions
          .Where(s => s.StudentId == studentId && s.ExerciseId == exerciseId)
          .ToListAsync();

      bool isSolved = submissions.Any(s => s.IsCorrect);
      bool isAttempted = submissions.Count >= 5;

      if (!isSolved && !isAttempted)
          throw new ProblemDetailsException(403, "SOLUTION_LOCKED", "Solve the exercise or exhaust 5 attempts to unlock.");

      var exercise = await _context.Exercises.FindAsync(exerciseId);
      return exercise!.SolutionCode;
  }
  ```

### 7.2 Socratic Progressive Hint Engine (2 Hints Max)
```csharp
public async Task<HintDto> GetNextHintAsync(Guid studentId, Guid exerciseId)
{
    // 1. Get hints already accessed by counting student interactions
    var currentHintCount = await _context.AiInteractions
        .CountAsync(i => i.StudentId == studentId && i.LessonId == exerciseId && i.Prompt.StartsWith("HINT_REQUEST"));

    if (currentHintCount >= 2)
        throw new ProblemDetailsException(409, "HINT_LIMIT_REACHED", "Maximum 2 hints permitted per exercise.");

    int requestedHintNumber = currentHintCount + 1;

    // 2. Query authored hints first
    var hint = await _context.Hints
        .FirstOrDefaultAsync(h => h.ExerciseId == exerciseId && h.HintNumber == requestedHintNumber);

    string hintContent = hint?.Content ?? await _aiClient.GenerateHintAsync(exerciseId, requestedHintNumber);

    // 3. Log hint consumption
    _context.AiInteractions.Add(new AiInteraction
    {
        InteractionId = Guid.NewGuid(),
        StudentId = studentId,
        LessonId = exerciseId,
        Prompt = $"HINT_REQUEST_{requestedHintNumber}",
        Response = hintContent,
        CreatedAt = DateTime.UtcNow
    });
    await _context.SaveChangesAsync();

    return new HintDto(requestedHintNumber, hintContent);
}
```

### 7.3 Quiz & Mock Exam Engine (3 Attempts + Score Policies)
```csharp
public int CalculateOfficialScore(List<QuizAttempt> completedAttempts, string scorePolicy)
{
    if (!completedAttempts.Any()) return 0;

    return scorePolicy.ToLower() switch
    {
        "highest" => completedAttempts.Max(a => a.Score),
        "latest"  => completedAttempts.OrderByDescending(a => a.SubmittedAt).First().Score,
        _         => completedAttempts.Max(a => a.Score)
    };
}
```

### 7.4 Weak-Topic SQL Diagnostic Aggregator (>40% Error Rate)
Run this optimized query inside `WeakTopicService`:
```csharp
public async Task<List<WeakTopicDto>> GetWeakTopicsAsync(Guid studentId)
{
    return await _context.QuizAnswers
        .Where(a => a.Attempt.StudentId == studentId)
        .GroupBy(a => new { a.Question.Lesson.UnitId, a.Question.Lesson.Unit.TitleAr, a.Question.Lesson.Unit.TitleEn })
        .Select(g => new
        {
            UnitId = g.Key.UnitId,
            TitleAr = g.Key.TitleAr,
            TitleEn = g.Key.TitleEn,
            TotalQuestions = g.Count(),
            IncorrectCount = g.Count(a => !a.IsCorrect)
        })
        .Where(x => (double)x.IncorrectCount / x.TotalQuestions > 0.40)
        .Select(x => new WeakTopicDto(x.UnitId, x.TitleAr, x.TitleEn, (double)x.IncorrectCount / x.TotalQuestions))
        .ToListAsync();
}
```

### 7.5 Gamification Engine (Points, Badges, Cairo Streaks, Leaderboards)

#### Cairo Calendar Day Login Streak Trigger
```csharp
public async Task UpdateLoginStreakAsync(Guid studentId)
{
    // Cairo Timezone (UTC+2 / UTC+3 DST)
    var cairoTz = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
    var todayCairo = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, cairoTz));

    var streak = await _context.Streaks.FirstOrDefaultAsync(s => s.StudentId == studentId);
    if (streak == null)
    {
        _context.Streaks.Add(new Streak
        {
            StreakId = Guid.NewGuid(),
            StudentId = studentId,
            CurrentStreak = 1,
            LongestStreak = 1,
            LastLoginDate = todayCairo,
            UpdatedAt = DateTime.UtcNow
        });
        return;
    }

    if (streak.LastLoginDate == todayCairo) return; // Already counted today

    if (streak.LastLoginDate == todayCairo.AddDays(-1))
    {
        // Consecutive day
        streak.CurrentStreak += 1;
        if (streak.CurrentStreak > streak.LongestStreak)
            streak.LongestStreak = streak.CurrentStreak;
    }
    else
    {
        // Broken streak
        streak.CurrentStreak = 1;
    }

    streak.LastLoginDate = todayCairo;
    streak.UpdatedAt = DateTime.UtcNow;
}
```

#### Milestone Badge Evaluation
```csharp
public async Task CheckMilestoneBadgesAsync(Guid studentId, int totalPoints)
{
    var earnedBadgeIds = await _context.StudentBadges
        .Where(b => b.StudentId == studentId)
        .Select(b => b.BadgeId)
        .ToListAsync();

    var eligibleBadges = await _context.Badges
        .Where(b => b.PointsThreshold <= totalPoints && !earnedBadgeIds.Contains(b.BadgeId))
        .ToListAsync();

    foreach (var badge in eligibleBadges)
    {
        _context.StudentBadges.Add(new StudentBadge
        {
            StudentId = studentId,
            BadgeId = badge.BadgeId,
            EarnedAt = DateTime.UtcNow
        });
    }
}
```

### 7.6 Content Revisions & Reviewer Approval Workflow
Modifying content writes to `CONTENT_REVISIONS`. Publishing writes to live tables:
```csharp
public async Task ApproveRevisionAsync(Guid revisionId, Guid reviewerId)
{
    using var tx = await _context.Database.BeginTransactionAsync();
    var revision = await _context.ContentRevisions.FindAsync(revisionId);
    if (revision == null || revision.Status != RevisionStatus.pending_review)
        throw new ProblemDetailsException(409, "REVISION_NOT_PENDING", "Revision is not pending.");

    // Apply JSON snapshot to live table based on entity_type
    if (revision.EntityType == "lesson")
    {
        var lessonData = JsonSerializer.Deserialize<LessonSnapshotDto>(revision.ContentSnapshot);
        var liveLesson = await _context.Lessons.FindAsync(revision.EntityId);
        if (liveLesson != null)
        {
            liveLesson.TitleAr = lessonData!.TitleAr;
            liveLesson.TitleEn = lessonData!.TitleEn;
            liveLesson.Content = lessonData!.Content;
            liveLesson.UpdatedAt = DateTime.UtcNow;
        }
    }

    revision.Status = RevisionStatus.approved;
    _context.ContentReviews.Add(new ContentReview
    {
        ReviewId = Guid.NewGuid(),
        RevisionId = revisionId,
        ReviewerId = reviewerId,
        Decision = ReviewDecision.approved,
        ReviewedAt = DateTime.UtcNow
    });

    _context.AuditLogs.Add(new AuditLog
    {
        LogId = Guid.NewGuid(),
        UserId = reviewerId,
        Action = "REVISION_APPROVED",
        Details = JsonSerializer.Serialize(new { revisionId, revision.EntityType }),
        CreatedAt = DateTime.UtcNow
    });

    await _context.SaveChangesAsync();
    await tx.CommitAsync();
}
```

---

## 8. External Integrations & Microservice Proxies

### 8.1 FastAPI AI Service Client (`X-Internal-Key` + Polly)
```csharp
public class AiServiceClient : IAiServiceClient
{
    private readonly HttpClient _http;
    public AiServiceClient(HttpClient http) => _http = http;

    public async Task<AiTutorResponseDto> AskTutorAsync(AiTutorRequestDto request)
    {
        var response = await _http.PostAsJsonAsync("/internal/v1/tutor", request);
        if (!response.IsSuccessStatusCode)
        {
            // Graceful degradation (NFR-RELI-002)
            return new AiTutorResponseDto("The AI Tutor is temporarily unavailable. Please review the textbook lesson.", new(), true);
        }
        return (await response.Content.ReadFromJsonAsync<AiTutorResponseDto>())!;
    }
}
```

### 8.2 Code Runner Proxy (`ICodeRunner`)
```csharp
public class CodeRunnerClient : ICodeRunner
{
    private readonly HttpClient _http;
    public CodeRunnerClient(HttpClient http) => _http = http;

    public async Task<RunResult> ExecuteAsync(RunRequest request, CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("/run", request, ct);
            if (!response.IsSuccessStatusCode)
                throw new ProblemDetailsException(503, "RUNNER_UNAVAILABLE", "Execution engine failed.");

            return (await response.Content.ReadFromJsonAsync<RunResult>(cancellationToken: ct))!;
        }
        catch (TaskCanceledException)
        {
            throw new ProblemDetailsException(503, "RUNNER_TIMEOUT", "Execution timed out (5s limit).");
        }
    }
}
```

---

## 9. Sprint-by-Sprint Execution Roadmap (Tasks BE-01 to BE-18)

Use this interactive checklist as your daily roadmap:

### 🏁 Phase 0: Foundation (Sprint 1 — Weeks 1–2)
- [ ] **Task `BE-01`**: Scaffold .NET Clean Architecture solution (`Domain`, `Application`, `Infrastructure`, `WebApi`).
- [ ] **Task `BE-02`**: Configure Npgsql, register 7 custom PostgreSQL enums, map all 37 tables, apply initial migration on Neon.
- [ ] **Task `BE-03`**: Setup Identity on `USERS`, password complexity, JWT generator (30 min), Refresh Token rotation (7 days, cookie).
- [ ] **Task `BE-04`**: Build student Parent Linking Code generator & parent registration endpoint.

### 🌟 Phase 1: MVP Delivery (Sprints 2–6 — Weeks 3–12)
- [ ] **Task `BE-05`**: Implement Curriculum navigation endpoints (`/subjects`, `/units`, `/lessons/{id}`).
- [ ] **Task `BE-06`**: Implement lesson progress engine (manual completion vs exercise-gated completion + 10 points).
- [ ] **Task `BE-07`**: Implement bilingual glossary API with search and pagination (`/glossary`).
- [ ] **Task `BE-08`**: Implement `ICodeRunner` client proxy with Polly timeout and `/code/run` endpoint.
- [ ] **Task `BE-09`**: Implement Exercise grading engine (5-submission limit, test evaluation, 20 points, solution unlock).
- [ ] **Task `BE-10`**: Implement Socratic hint allocator (`/exercises/{id}/hints`, max 2 hints).
- [ ] **Task `BE-11`**: Implement Quiz assessment engine (3-attempt limit, Highest/Latest score policy, 5 pts/answer).
- [ ] **Task `BE-12`**: Implement weak-topic SQL diagnostic aggregator (>40% error rate).
- [ ] **Task `BE-13`**: Implement FastAPI client proxy with `X-Internal-Key` and expose `/api/v1/ai/tutor`.
- [ ] **Task `BE-14`**: Implement aggregated student dashboard endpoint (`/users/me/dashboard`).

### 🚀 Phase 2: Growth Release (Sprints 7–12 — Weeks 13–24)
- [ ] **Task `BE-15`**: Implement timed mock exam session manager and background expiration auto-sealing worker.
- [ ] **Task `BE-16`**: Implement Cairo timezone daily login streaks, badge evaluator, and dual leaderboards (All-time & Weekly).
- [ ] **Task `BE-17`**: Implement read-only parent monitoring portal with student linking security.
- [ ] **Task `BE-18`**: Implement `CONTENT_REVISIONS` snapshot pipeline, Reviewer approval endpoints, and `AUDIT_LOGS`.

---

## 10. Essential EF Core & CLI Cheat Sheet

Keep these commands at your fingertips:

```bash
# 1. Add a new migration (Always specify project contexts)
dotnet ef migrations add Initial_37_Tables --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi

# 2. Apply migrations to Neon PostgreSQL
dotnet ef database update --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi

# 3. Add a migration for Infrastructure refresh_tokens
dotnet ef migrations add Add_RefreshTokens --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi --context AppIdentityDbContext

# 4. Generate SQL script for supervisor/academic review
dotnet ef migrations script --project src/CodeBac.Infrastructure --startup-project src/CodeBac.WebApi -o schema_migration.sql

# 5. Run tests locally
dotnet test --logger "console;verbosity=detailed"
```

---

*This handbook is your single source of truth for all backend engineering decisions on CodeBac. Keep it open while coding!*

