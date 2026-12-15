using CodeBac.Application.DTOs.Progress;
using CodeBac.Domain.Entities;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Shared manager for student parent-linking codes, regeneration/revocation, and
/// parent-student linking invariants (§9.9).
/// </summary>
public interface IParentLinkingService
{
    ParentLinkingCode CreateInitialCode(Guid studentId, DateTime now);

    Task<LinkingCodeDto> GetOrCreateActiveCodeAsync(
        Guid studentId,
        DateTime now,
        CancellationToken ct = default);

    Task<LinkingCodeDto> RegenerateCodeAsync(
        Guid studentId,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Validates and claims an active linking code inside the caller's open transaction
    /// (used during parent registration). Returns the linked student id.
    /// </summary>
    Task<Guid> ClaimCodeForNewParentAsync(
        string linkingCode,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Links an existing authenticated parent account to the student identified by the linking code.
    /// </summary>
    Task<ParentStudentDto> LinkExistingParentAsync(
        Guid parentId,
        string linkingCode,
        DateTime now,
        CancellationToken ct = default);
}

