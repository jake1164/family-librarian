namespace FamilyLibrarian.Contracts.Providers;

// A source's own account information, for administrators only. It is information: nothing here approves anything, and no
// value says that an account is ready. A null fact was not reported and is shown as unknown, never as zero.

/// <param name="State"><c>Available</c>, <c>Unavailable</c> (it could not be read) or <c>NotSupported</c>.</param>
/// <param name="NotShown">Accounts the source has beyond those listed.</param>
/// <param name="CountVerified">False when the source did not say how many accounts it has.</param>
public sealed record ProviderAccountsResponse(
    string State,
    IReadOnlyList<ProviderAccountResponse> Accounts,
    int NotShown = 0,
    bool CountVerified = true);

/// <summary>The one account a waiting copy belongs to, when that can be told.</summary>
/// <param name="State">
/// <c>Matched</c>, <c>Unmatched</c> (it cannot be tied to exactly one account), <c>Unavailable</c> or <c>None</c> (there
/// is nothing to say).
/// </param>
public sealed record ProviderCopyAccountResponse(string State, ProviderAccountResponse? Account = null);

/// <param name="SourcesVerified">False when the list of sources may be incomplete.</param>
/// <param name="Facts">Present only for a <c>Current</c> or <c>Stale</c> observation.</param>
public sealed record ProviderAccountResponse(
    string AccountId,
    string? Label,
    IReadOnlyList<string> Sources,
    int SourcesNotShown,
    bool SourcesVerified,
    ProviderAccountObservationResponse Observation,
    ProviderAccountFactsResponse? Facts,
    ProviderAccountCapacityResponse? Capacity);

/// <param name="State"><c>Current</c>, <c>Stale</c>, <c>Unavailable</c> or <c>NotConfigured</c>, as the source says.</param>
/// <param name="ObservedAtUtc">When the source last read the facts successfully, in its own words.</param>
public sealed record ProviderAccountObservationResponse(
    string State,
    DateTimeOffset? ObservedAtUtc = null,
    DateTimeOffset? LastAttemptAtUtc = null,
    DateTimeOffset? NextRefreshAtUtc = null,
    string? LastErrorCode = null,
    long? StaleAfterSeconds = null,
    string? Provenance = null);

/// <param name="ObligationsObservedAtUtc">Dates the open count and limit only. Null when the source did not say.</param>
/// <param name="Warnings">Null when the source did not report warnings at all.</param>
public sealed record ProviderAccountFactsResponse(
    long? UploadedBytes = null,
    long? DownloadedBytes = null,
    double? Ratio = null,
    bool RatioUnbounded = false,
    long? BonusPoints = null,
    long? FreeDownloadAllowances = null,
    long? OpenObligations = null,
    long? ObligationLimit = null,
    bool? Connectable = null,
    bool? SessionValid = null,
    IReadOnlyList<ProviderAccountWarningResponse>? Warnings = null,
    int WarningsNotShown = 0,
    bool WarningsVerified = true,
    DateTimeOffset? ObligationsObservedAtUtc = null,
    ProviderAccountVipResponse? Vip = null);

public sealed record ProviderAccountVipResponse(bool Active, DateTimeOffset? UntilUtc = null);

public sealed record ProviderAccountWarningResponse(string? Code, string? Message);

/// <summary>The source's own local count of approvals, apart from anything an account service reports.</summary>
public sealed record ProviderAccountCapacityResponse(
    long? PendingApprovals = null,
    long? PendingApprovalLimit = null,
    long? UncertainSubmissions = null,
    DateTimeOffset? ObservedAtUtc = null);
