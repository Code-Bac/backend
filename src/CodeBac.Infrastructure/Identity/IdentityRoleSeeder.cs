using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Identity;

/// <summary>
/// Idempotently seeds the ASP.NET Identity roles matching <see cref="UserRole"/>
/// so clean databases (CI, local dev, fresh deployments) can register and assign roles
/// without manual SQL setup.
/// </summary>
public static class IdentityRoleSeeder
{
    private static readonly string[] RequiredRoles =
    [
        nameof(UserRole.Student),
        nameof(UserRole.Parent),
        nameof(UserRole.Admin),
        nameof(UserRole.Reviewer)
    ];

    public static async Task EnsureRolesAsync(
        CodeBacDbContext db,
        RoleManager<IdentityRole<Guid>> roleManager,
        CancellationToken ct = default)
    {
        if (db.Database.IsRelational())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(hashtext('codebac:seed:roles'));", ct);

            await CreateMissingRolesAsync(roleManager);
            await tx.CommitAsync(ct);
            return;
        }

        await CreateMissingRolesAsync(roleManager);
    }

    private static async Task CreateMissingRolesAsync(RoleManager<IdentityRole<Guid>> roleManager)
    {
        foreach (var roleName in RequiredRoles)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                var result = await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
                if (!result.Succeeded)
                {
                    var errors = string.Join("; ", result.Errors.Select(e => e.Description));
                    throw new InvalidOperationException($"Failed to create Identity role '{roleName}': {errors}");
                }
            }
        }
    }
}

