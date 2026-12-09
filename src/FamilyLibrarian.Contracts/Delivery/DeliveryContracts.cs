namespace FamilyLibrarian.Contracts.Delivery;

public sealed record DeliveryTargetResponse(
    Guid Id,
    string Provider,
    string Name,
    string Address,
    bool IsEnabled,
    bool SendByDefault,
    uint Version);

/// <summary>Whether an administrator has set up the shared delivery service. Deliberately carries no configuration detail.</summary>
public sealed record KindleDeliveryAvailabilityResponse(bool IsAvailable);

/// <summary>A blank <paramref name="Name"/> picks the next free "Kindle" name.</summary>
public sealed record AddKindleRequest(string? Name, string Address, bool SendByDefault);

/// <summary>A blank <paramref name="Name"/> keeps the current one.</summary>
public sealed record UpdateKindleRequest(string? Name, string Address, uint ExpectedVersion);

public sealed record SetKindleSendByDefaultRequest(bool SendByDefault, uint ExpectedVersion);

public sealed record SetKindleEnabledRequest(bool Enabled, uint ExpectedVersion);

/// <summary>The admin accounts page's "add Kindle" action. Deliberately no <c>SendByDefault</c> -- that request-time preference stays the account owner's own decision.</summary>
public sealed record AdminAddKindleRequest(string? Name, string Address);

/// <summary>One of an account's Kindles on the admin accounts page.</summary>
public sealed record KindleDeliverySummaryResponse(Guid Id, string Name, string Address, bool IsEnabled, uint Version);

public sealed record TestKindleDeliveryResponse(bool Succeeded, string Message);

/// <summary>Without <paramref name="DeliveryTargetIds"/> the book goes to the default Kindles, or the only one.</summary>
public sealed record SendExistingBookRequest(
    Guid WorkId, bool ConfirmLowConfidenceMatch = false, IReadOnlyList<Guid>? DeliveryTargetIds = null);

/// <summary>
/// <paramref name="RequiresConfirmation"/> is set when the matched copy was
/// found by title/author, not a verified identifier -- resend with
/// <see cref="SendExistingBookRequest.ConfirmLowConfidenceMatch"/> set to
/// actually send it.
/// </summary>
public sealed record SendExistingBookResponse(
    bool Succeeded, string? Message, Guid? AttemptId = null, bool RequiresConfirmation = false,
    IReadOnlyList<Guid>? AttemptIds = null);

public sealed record PersonalDeliveryAttemptResponse(
    Guid Id, Guid DeliveryId, Guid? RequestId, string? BookTitle,
    string Status, string ConfirmationStatus, int AttemptNumber, string? FailureReason,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, DateTimeOffset? ConfirmedAtUtc,
    Guid LatestAttemptId, bool CanRetry, DateTimeOffset? NextAutomaticRetryAtUtc, bool AutomaticRetriesExhausted,
    string? KindleName = null);
