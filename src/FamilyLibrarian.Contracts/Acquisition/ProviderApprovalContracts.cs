namespace FamilyLibrarian.Contracts.Acquisition;

// A provider's approval offer, shown to an administrator. Every word of text is the provider's own; Family Librarian
// shows it and sends back the choice, and knows nothing about what a cost or condition means.

/// <summary>What a request's waiting provider jobs offer now, and the record of approvals so far.</summary>
public sealed record ProviderApprovalsResponse(
    IReadOnlyList<ProviderApprovalResponse> Approvals,
    IReadOnlyList<ProviderApprovalEventResponse> History);

public sealed record ProviderApprovalResponse(
    Guid JobId,
    Guid RequestFormatId,
    string ProviderName,
    string? Phase,
    string? Message,
    string? OfferId,
    string? Confirmation,
    IReadOnlyList<ProviderApprovalActionResponse> Actions,
    ProviderApprovalLinkResponse? Link,
    DateTimeOffset? NextCheckAtUtc,
    ProviderApprovalCheckResponse? Check,
    ProviderApprovalAuthorizationResponse? Authorization,
    bool CanApprove,
    string? CannotApproveReason,
    bool Unreachable);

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
    string? Acknowledgement);

/// <summary>A page the administrator may open to act at the source. Untrusted text; never a download address.</summary>
public sealed record ProviderApprovalLinkResponse(string Url, string? Label);

public sealed record ProviderApprovalCheckResponse(bool Available, DateTimeOffset? AvailableAtUtc, int? Remaining);

public sealed record ProviderApprovalAuthorizationResponse(
    string State, string? ActionId, bool? AllowsCost, DateTimeOffset? ApprovedAtUtc, DateTimeOffset? ExpiresAtUtc);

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
