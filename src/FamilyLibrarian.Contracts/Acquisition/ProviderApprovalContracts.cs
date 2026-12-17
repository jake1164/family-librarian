namespace FamilyLibrarian.Contracts.Acquisition;

// A provider's approval offer, shown to an administrator. Every word of text is the provider's own; Family Librarian
// shows it and sends back the choice, and knows nothing about what a cost or condition means.

/// <summary>
/// What a request's waiting provider jobs offer now, the record of approvals so far, and where each chosen copy stands.
/// </summary>
public sealed record ProviderApprovalsResponse(
    IReadOnlyList<ProviderApprovalResponse> Approvals,
    IReadOnlyList<ProviderApprovalEventResponse> History,
    IReadOnlyList<ProviderCopyResponse>? Copies = null);

/// <summary>One chosen copy, from review to delivery. A null fact was not reported and is not to be guessed.</summary>
/// <param name="CandidateReference">The source's own id for the release, to recognise it among search results.</param>
/// <param name="ChipStatus">With <paramref name="ProgressCode"/>, what the shared status chip is colored by.</param>
/// <param name="Alternatives">
/// <c>Open</c>, <c>AcknowledgeToStart</c> (approved and waiting at the source) or <c>Closed</c>. Presentation only: the
/// host refuses a competing start whatever a page offers.
/// </param>
/// <param name="DeliveryUrl">The family library's own page for the delivered book. Never a source's page.</param>
public sealed record ProviderCopyResponse(
    Guid JobId,
    Guid RequestFormatId,
    string MediaType,
    string ProviderId,
    string ProviderName,
    string CandidateReference,
    ProviderCopyReleaseResponse? Release,
    string Stage,
    string ChipStatus,
    string? ProgressCode,
    string Label,
    string Explanation,
    string Alternatives,
    bool CanCancel,
    bool CanRetryWithdrawal,
    double? ProgressPercent = null,
    long? BytesCompleted = null,
    long? BytesTotal = null,
    DateTimeOffset? ApprovedAtUtc = null,
    DateTimeOffset? LastCheckedAtUtc = null,
    DateTimeOffset? NextCheckAtUtc = null,
    string? ObservedCost = null,
    DateTimeOffset? ObservedCostAtUtc = null,
    string? DeliveryUrl = null,
    string? HoldMessage = null,
    DateTimeOffset? HoldSinceUtc = null,
    DateTimeOffset? WithdrawalTriedAtUtc = null,
    bool CanReconcile = false,
    string? InspectionUrl = null,
    bool InspectionRestricted = false);

/// <summary>The release as it was shown when the copy was asked for. Every text is the source's own.</summary>
public sealed record ProviderCopyReleaseResponse(
    string? Title,
    string? Author,
    string? ReleaseName,
    string? Format,
    string? Language,
    long? SizeBytes,
    string? SourceSummary,
    string? ReleaseConcern,
    string? Availability,
    string? PolicyReason,
    string? CostState,
    string? CostSummary,
    long? CostBytes,
    DateTimeOffset ObservedAtUtc,
    DateTimeOffset? CostObservedAtUtc = null);

public sealed record ProviderApprovalResponse(
    Guid JobId,
    Guid RequestFormatId,
    string ProviderName,
    string? Phase,
    string? Message,
    string? OfferId,
    string? Confirmation,
    IReadOnlyList<ProviderApprovalActionResponse> Actions,
    DateTimeOffset? NextCheckAtUtc,
    ProviderApprovalCheckResponse? Check,
    ProviderApprovalAuthorizationResponse? Authorization,
    bool CanApprove,
    string? CannotApproveReason,
    bool Unreachable,
    string? WithheldReason = null);

/// <param name="AllowsCost">Whether choosing this permits a download that costs something, or whose cost is not readable.</param>
/// <param name="CostState"><c>None</c>, <c>Incurred</c> or <c>Unknown</c>; unknown is never read as free.</param>
/// <param name="Acknowledgement">When present, the administrator must accept this text separately.</param>
public sealed record ProviderApprovalActionResponse(
    string Id,
    string Label,
    bool AllowsCost,
    string? CostState,
    string? CostSummary,
    IReadOnlyList<string> Warnings,
    string? Acknowledgement,
    long? MaxCostBytes = null,
    bool ConfirmsHold = false);

public sealed record ProviderApprovalCheckResponse(bool Available, DateTimeOffset? AvailableAtUtc, int? Remaining);

/// <param name="Profile"><c>Finite</c>, <c>Persistent</c> (stays until used or withdrawn) or <c>Unreadable</c>.</param>
/// <param name="MaxCostBytes">The ceiling of an approval that allows a counted download; null when none was stated.</param>
public sealed record ProviderApprovalAuthorizationResponse(
    string State, string? ActionId, bool? AllowsCost, DateTimeOffset? ApprovedAtUtc, DateTimeOffset? ExpiresAtUtc,
    string Profile = "Finite", long? MaxCostBytes = null);

public sealed record ProviderApprovalEventResponse(
    Guid JobId,
    DateTimeOffset AtUtc,
    string Type,
    string? Origin,
    string? ActionId,
    bool? AllowsCost,
    bool? Acknowledged,
    string? ShownCost,
    IReadOnlyList<string> Warnings,
    string? ObservedCost,
    string? Message);

public sealed record ApproveProviderCopyRequest(string OfferId, string ActionId, bool Confirmed, bool Acknowledged);

/// <param name="Outcome">
/// <c>Applied</c>, <c>Unknown</c> (no answer; it may have been applied), <c>Refused</c>, <c>Throttled</c>,
/// <c>Blocked</c> (a rule here; nothing was sent), <c>OfferChanged</c> and the like.
/// </param>
public sealed record ProviderApprovalCommandResponse(
    string Outcome,
    string? Message,
    string? Code,
    int? RetryAfterSeconds,
    ProviderApprovalResponse? Approval);
