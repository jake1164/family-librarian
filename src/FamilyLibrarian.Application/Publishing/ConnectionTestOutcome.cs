using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

/// <param name="Readiness">
/// Separate results for destinations that can tell reachability, library access and upload permission apart. Null for a
/// destination that only reports one overall answer.
/// </param>
public sealed record ConnectionTestOutcome(
    bool Succeeded,
    string Message,
    bool RequiresSftpHostKeyTrust = false,
    string? SftpHostKeyFingerprint = null,
    PublishingReadiness? Readiness = null);

/// <summary>
/// The named checks behind one connection test. They are kept apart because a passing login or read proves nothing about
/// permission to upload; <see cref="UploadPermission"/> is <see cref="PublishingCheckResult.Unverified"/> whenever no
/// reliable read-only evidence exists, and no check ever writes anything to the destination.
/// </summary>
public sealed record PublishingReadiness(
    PublishingCheckResult Connection,
    PublishingCheckResult LibraryAccess,
    PublishingCheckResult UploadPermission,
    string? ConnectionDetail = null,
    string? LibraryAccessDetail = null,
    string? UploadPermissionDetail = null,
    string? UploadCleanupWarning = null);
