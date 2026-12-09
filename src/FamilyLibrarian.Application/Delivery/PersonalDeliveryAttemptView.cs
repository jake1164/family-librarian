using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Application.Delivery;

public sealed record PersonalDeliveryAttemptView(
    Guid Id, Guid DeliveryId, Guid? RequestId, string? BookTitle,
    DeliveryAttemptStatus Status, DeliveryConfirmationStatus ConfirmationStatus,
    int AttemptNumber, string? FailureReason, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc, DateTimeOffset? ConfirmedAtUtc, Guid LatestAttemptId,
    bool CanRetry, DateTimeOffset? NextAutomaticRetryAtUtc, bool AutomaticRetriesExhausted,
    string? KindleName = null)
{
    public static PersonalDeliveryAttemptView From(DeliveryAttempt attempt, Guid latestId, DeliveryTarget? target)
    {
        // Nothing more can be sent to a deleted Kindle, so neither a person nor the sweep is offered a retry.
        var actionable = latestId == attempt.Id && target is not { IsDeleted: true };
        return new(
            attempt.Id, attempt.DeliveryId, attempt.RequestId, attempt.BookTitle,
            attempt.Status, attempt.ConfirmationStatus, attempt.AttemptNumber, attempt.FailureReason,
            attempt.CreatedAtUtc, attempt.CompletedAtUtc, attempt.ConfirmedAtUtc, latestId,
            actionable && DeliveryRetryPolicy.CanRetry(attempt.Status, attempt.ConfirmationStatus),
            DeliveryRetryPolicy.NextAutomaticRetryAt(attempt.Status, attempt.IsRetryable, attempt.AttemptNumber,
                attempt.CompletedAtUtc, actionable),
            actionable && attempt.Status == DeliveryAttemptStatus.Failed && attempt.IsRetryable &&
                attempt.AttemptNumber >= DeliveryRetryPolicy.MaxAttempts,
            target?.Name);
    }
}
