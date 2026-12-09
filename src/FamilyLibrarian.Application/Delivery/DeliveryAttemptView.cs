using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Application.Delivery;

/// <summary>
/// The admin Publishing Queue's read model for one Kindle delivery attempt.
/// </summary>
/// <remarks>
/// <see cref="RequestId"/>/<see cref="WorkId"/> are
/// null for the existing-book fast path, which has no <c>BookRequest</c> at
/// all. Requester identity is joined here specifically because this is an
/// administrator-only view (mirroring <c>AdminBookRequestView</c>) -- the
/// current Kindle target is included for support, explicitly separate from
/// historical send evidence: attempts did not retain the dispatched address.
/// </remarks>
public sealed record DeliveryAttemptView(
    Guid Id,
    Guid? RequestId,
    Guid? WorkId,
    string? WorkTitle,
    string RequesterDisplayName,
    string RequesterEmail,
    string ExternalBookId,
    DeliveryAttemptStatus Status,
    int AttemptNumber,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    Guid DeliveryId,
    DeliveryConfirmationStatus ConfirmationStatus,
    DateTimeOffset? ConfirmedAtUtc,
    bool IsLatest,
    bool IsRetryable,
    string Provider,
    string BookFormat,
    bool Convert,
    DateTimeOffset? StartedAtUtc,
    string? CurrentTargetAddress,
    bool? CurrentTargetEnabled,
    string? KindleName,
    bool KindleDeleted)
{
    public bool CanRetry => IsLatest && !KindleDeleted && DeliveryRetryPolicy.CanAdminRetry(Status, ConfirmationStatus);
    public DateTimeOffset? NextAutomaticRetryAtUtc => KindleDeleted ? null : DeliveryRetryPolicy.NextAutomaticRetryAt(
        Status, IsRetryable, AttemptNumber, CompletedAtUtc, IsLatest);
    public bool AutomaticRetriesExhausted => IsLatest && !KindleDeleted && Status == DeliveryAttemptStatus.Failed &&
        IsRetryable && AttemptNumber >= DeliveryRetryPolicy.MaxAttempts;

    /// <summary>
    /// True when this is the end of its retry chain with no automatic path
    /// forward -- a terminal failure, an ambiguous submission, or a
    /// user-reported non-arrival -- so an admin needs to look at it. Mirrors
    /// the trigger for <c>NotificationService.RecordDeliveryNeedsAttentionAsync</c>.
    /// </summary>
    public bool NeedsAttention => IsLatest && !KindleDeleted && (
        ConfirmationStatus == DeliveryConfirmationStatus.ReportedMissing ||
        Status == DeliveryAttemptStatus.SubmissionUnknown ||
        (Status == DeliveryAttemptStatus.Failed && (!IsRetryable || AttemptNumber >= DeliveryRetryPolicy.MaxAttempts)));
}
