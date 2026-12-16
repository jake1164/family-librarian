namespace FamilyLibrarian.Application.Providers;

// A provider's GET /accounts answer after validation: only the agreed fields, already safe to show an administrator.
// It is information only. Nothing here approves anything, and a null fact was not reported (never zero).

/// <param name="NotShown">Accounts the provider has beyond those kept.</param>
/// <param name="CountVerified">False when the provider's own total is missing or impossible.</param>
/// <param name="RepeatedIds">Account ids sent on more than one row, which therefore identify no single account.</param>
public sealed record ProviderAccountList(
    IReadOnlyList<ProviderAccount> Accounts, int NotShown, bool CountVerified,
    IReadOnlyList<string>? RepeatedIds = null);

/// <param name="SourcesVerified">False when the list of sources may be incomplete.</param>
/// <param name="Facts">Present only for a current or stale observation.</param>
public sealed record ProviderAccount(
    string AccountId,
    string? Label,
    IReadOnlyList<string> Sources,
    int SourcesNotShown,
    bool SourcesVerified,
    ProviderAccountObservation Observation,
    ProviderAccountFacts? Facts,
    ProviderAccountCapacity? Capacity);

public enum ProviderAccountObservationState
{
    Unavailable,
    Current,
    Stale,
    NotConfigured
}

/// <param name="ObservedAtUtc">When the provider last read the facts successfully, as it reports it.</param>
public sealed record ProviderAccountObservation(
    ProviderAccountObservationState State,
    DateTimeOffset? ObservedAtUtc = null,
    DateTimeOffset? LastAttemptAtUtc = null,
    DateTimeOffset? NextRefreshAtUtc = null,
    string? LastErrorCode = null,
    long? StaleAfterSeconds = null,
    string? Provenance = null);

/// <param name="ObligationsObservedAtUtc">Dates the open count and limit only. Null when the source did not say.</param>
/// <param name="HomeAddress">The public address of the source's own home connection. Never sent to the browser with the
/// account facts; only the browser link settings use it.</param>
/// <param name="Warnings">Null when the provider did not report warnings at all.</param>
public sealed record ProviderAccountFacts(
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
    IReadOnlyList<ProviderAccountWarning>? Warnings = null,
    int WarningsNotShown = 0,
    bool WarningsVerified = true,
    DateTimeOffset? ObligationsObservedAtUtc = null,
    string? HomeAddress = null,
    ProviderAccountVip? Vip = null);

/// <summary>Whether the source says the account is VIP now, and when that ends if it said.</summary>
public sealed record ProviderAccountVip(bool Active, DateTimeOffset? UntilUtc = null);

public sealed record ProviderAccountWarning(string? Code, string? Message);

/// <summary>The provider's own local count of approvals, apart from anything an account service reports.</summary>
public sealed record ProviderAccountCapacity(
    long? PendingApprovals = null,
    long? PendingApprovalLimit = null,
    long? UncertainSubmissions = null,
    DateTimeOffset? ObservedAtUtc = null);
