namespace CodeBac.Application.Interfaces;

/// <summary>
/// Validates that a JWT's subject is still active and its security stamp has not been rotated
/// (e.g., due to suspension, ban, deletion, role transition, or password reset/change).
/// </summary>
public interface IUserSessionValidator
{
    Task<bool> IsSessionValidAsync(Guid userId, string? securityStampClaim, CancellationToken ct = default);

    void InvalidateUser(Guid userId);
}

