using System.Net;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Identity;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

/// <summary>
/// Handbook Module: DELETE /api/v1/users/me — account anonymization.
/// Policy: anonymize PII, keep academic records, delete community content,
/// revoke refresh tokens, delete parent links. Idempotent.
/// </summary>
public class AccountAnonymizationTests : IClassFixture<TestWebApplicationFactory>, IDisposable
{
    private readonly TestWebApplicationFactory _factory;
    private readonly List<IServiceScope> _scopes = [];

    public AccountAnonymizationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CodeBacDbContext GetDb()
    {
        var scope = _factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    private UserManager<AppUser> GetUserManager()
    {
        var scope = _factory.Services.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    }

    public void Dispose()
    {
        foreach (var s in _scopes) s.Dispose();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private static async Task<Guid> SeedStudentAsync(
        CodeBacDbContext db, UserManager<AppUser> um,
        string? emailPrefix = null)
    {
        var id = Guid.NewGuid();
        var email = $"{emailPrefix ?? "anon"}_{id:N}@codebac.org";

        // Domain user
        db.Users.Add(new User
        {
            Id = id,
            Email = email,
            FullName = "Real Name",
            Role = UserRole.Student,
            Gender = GenderType.Male,
            EmailVerified = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        db.StudentProfiles.Add(new StudentProfile
        {
            StudentId = id,
            TotalPoints = 100,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        // Identity user (needs email confirmed for login to succeed)
        var appUser = new AppUser
        {
            Id = id,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            FullName = "Real Name",
            EmailConfirmed = true
        };
        await um.CreateAsync(appUser, "Test@1234!");
        await um.AddToRoleAsync(appUser, "Student");

        return id;
    }

    private static async Task SeedRefreshTokenAsync(CodeBacDbContext db, Guid userId)
    {
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = userId,
            TokenHash = $"hash_{Guid.NewGuid():N}",
            IsRevoked = false,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task SeedParentLinksAsync(CodeBacDbContext db, Guid studentId)
    {
        var parentId = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = parentId,
            Email = $"parent_{parentId:N}@codebac.org",
            FullName = "Parent",
            Role = UserRole.Parent,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        db.ParentLinkingCodes.Add(new ParentLinkingCode
        {
            StudentId = studentId,
            Code = "TESTCODE",
            IsUsed = false,
            CreatedAt = DateTime.UtcNow
        });
        db.ParentStudentRelationships.Add(new ParentStudentRelationship
        {
            ParentId = parentId,
            StudentId = studentId,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task<(Guid postId, Guid answerId)> SeedCommunityContentAsync(
        CodeBacDbContext db, Guid authorId)
    {
        var postId = Guid.NewGuid();
        var answerId = Guid.NewGuid();

        db.CommunityPosts.Add(new CommunityPost
        {
            Id = postId,
            UserId = authorId,
            Title = "Test question",
            Content = "What is recursion?",
            CreatedAt = DateTime.UtcNow
        });
        db.CommunityAnswers.Add(new CommunityAnswer
        {
            Id = answerId,
            PostId = postId,
            UserId = authorId,
            Content = "My answer",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        return (postId, answerId);
    }

    private static async Task<Guid> SeedExerciseSubmissionAsync(CodeBacDbContext db, Guid studentId)
    {
        // Need a real Exercise row (and its parents) to satisfy FKs.
        var subjectId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var lessonId = Guid.NewGuid();
        var exerciseId = Guid.NewGuid();
        var submissionId = Guid.NewGuid();

        db.Subjects.Add(new Subject
        {
            Id = subjectId, TitleAr = "أ", TitleEn = $"AnonSub {subjectId:N}",
            CreatedAt = DateTime.UtcNow
        });
        db.Units.Add(new Unit
        {
            Id = unitId, SubjectId = subjectId, TitleAr = "و", TitleEn = "U",
            OrderIndex = 1, CreatedAt = DateTime.UtcNow
        });
        db.Lessons.Add(new Lesson
        {
            Id = lessonId, UnitId = unitId, TitleAr = "د", TitleEn = "L",
            OrderIndex = 1, CreatedAt = DateTime.UtcNow
        });
        db.Exercises.Add(new Exercise
        {
            Id = exerciseId, LessonId = lessonId,
            Title = "Ex", Description = "Desc",
            SolutionCode = "pass", CreatedAt = DateTime.UtcNow
        });
        db.ExerciseSubmissions.Add(new ExerciseSubmission
        {
            Id = submissionId,
            StudentId = studentId,
            ExerciseId = exerciseId,
            SubmittedCode = "print('hi')",
            Status = SubmissionStatus.Completed,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return submissionId;
    }

    // ── Tests ──────────────────────────────────────────────────────────────────

    /// <summary>T1: PII is nulled on the domain USERS row.</summary>
    [Fact]
    public async Task DeleteMe_NullsPiiOnDomainUser()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "pii");

        var client = _factory.CreateAuthenticatedClient(studentId);
        var response = await client.DeleteAsync("/api/v1/users/me");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var db2 = GetDb();
        var user = await db2.Users.FindAsync(studentId);
        user.Should().NotBeNull();
        user!.FullName.Should().Be("Deleted Student");
        user.Email.Should().Be($"deleted+{studentId:N}@codebac.invalid");
        user.Gender.Should().BeNull();
        user.EmailVerified.Should().BeFalse();
        user.IsActive.Should().BeFalse();
    }

    /// <summary>T2: Identity row is anonymized — login must fail after deletion.</summary>
    [Fact]
    public async Task DeleteMe_AnonymizesIdentityRow()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "identity");

        var client = _factory.CreateAuthenticatedClient(studentId);
        await client.DeleteAsync("/api/v1/users/me");

        var um2 = GetUserManager();
        var appUser = await um2.FindByIdAsync(studentId.ToString());
        appUser.Should().NotBeNull();
        appUser!.Email.Should().EndWith("@codebac.invalid");
        appUser.PasswordHash.Should().BeNull();         // unverifiable
        appUser.EmailConfirmed.Should().BeFalse();
    }

    /// <summary>T3: All refresh tokens are revoked (audit rows kept).</summary>
    [Fact]
    public async Task DeleteMe_RevokesRefreshTokens()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "tokens");
        await SeedRefreshTokenAsync(db, studentId);
        await SeedRefreshTokenAsync(db, studentId);

        var client = _factory.CreateAuthenticatedClient(studentId);
        await client.DeleteAsync("/api/v1/users/me");

        var db2 = GetDb();
        var anyActive = await db2.RefreshTokens
            .AnyAsync(t => t.UserId == studentId && !t.IsRevoked);
        anyActive.Should().BeFalse("all tokens must be revoked");

        var totalTokens = await db2.RefreshTokens.CountAsync(t => t.UserId == studentId);
        totalTokens.Should().Be(2, "audit rows must be kept");
    }

    /// <summary>T4: Parent linking codes and relationships are deleted.</summary>
    [Fact]
    public async Task DeleteMe_DeletesParentLinks()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "parentlink");
        await SeedParentLinksAsync(db, studentId);

        var client = _factory.CreateAuthenticatedClient(studentId);
        await client.DeleteAsync("/api/v1/users/me");

        var db2 = GetDb();
        var codes = await db2.ParentLinkingCodes.AnyAsync(c => c.StudentId == studentId);
        var rels = await db2.ParentStudentRelationships
            .AnyAsync(r => r.StudentId == studentId || r.ParentId == studentId);
        codes.Should().BeFalse("linking codes must be deleted");
        rels.Should().BeFalse("parent relationships must be deleted");
    }

    /// <summary>T5: Community posts and answers are deleted.</summary>
    [Fact]
    public async Task DeleteMe_DeletesCommunityContent()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "community");
        var (postId, answerId) = await SeedCommunityContentAsync(db, studentId);

        var client = _factory.CreateAuthenticatedClient(studentId);
        await client.DeleteAsync("/api/v1/users/me");

        var db2 = GetDb();
        (await db2.CommunityPosts.FindAsync(postId)).Should().BeNull("post must be deleted");
        (await db2.CommunityAnswers.FindAsync(answerId)).Should().BeNull("answer must be deleted");
    }

    /// <summary>T6: Exercise submissions (academic records) are kept.</summary>
    [Fact]
    public async Task DeleteMe_KeepsAcademicRecords()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "academic");
        var submissionId = await SeedExerciseSubmissionAsync(db, studentId);

        var client = _factory.CreateAuthenticatedClient(studentId);
        await client.DeleteAsync("/api/v1/users/me");

        var db2 = GetDb();
        var submission = await db2.ExerciseSubmissions.FindAsync(submissionId);
        submission.Should().NotBeNull("academic records must be kept");
        submission!.StudentId.Should().Be(studentId);
    }

    /// <summary>T7: Repeat call returns 204 without error (idempotent).</summary>
    [Fact]
    public async Task DeleteMe_IsIdempotent()
    {
        var db = GetDb();
        var um = GetUserManager();
        var studentId = await SeedStudentAsync(db, um, "idempotent");

        var client = _factory.CreateAuthenticatedClient(studentId);
        var r1 = await client.DeleteAsync("/api/v1/users/me");
        var r2 = await client.DeleteAsync("/api/v1/users/me");

        r1.StatusCode.Should().Be(HttpStatusCode.NoContent);
        r2.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    /// <summary>T8: Non-student role (e.g. admin) receives 403.</summary>
    [Fact]
    public async Task DeleteMe_Returns403ForNonStudent()
    {
        var adminId = Guid.NewGuid();
        var client = _factory.CreateAuthenticatedClient(adminId, role: "admin");
        var response = await client.DeleteAsync("/api/v1/users/me");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
