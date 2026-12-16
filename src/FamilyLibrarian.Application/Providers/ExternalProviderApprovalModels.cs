namespace FamilyLibrarian.Application.Providers;

// Protocol v2 supervised acquisition (docs/04 §8c). Family Librarian shows what a provider offers and sends back the
// administrator's choice. It does not know what a provider's cost or conditions mean, and decides nothing about them.

/// <summary>Whether a download uses up something the administrator's account with the source has a limit on.</summary>
public enum ProviderCostState
{
    /// <summary>Not established. The default, so an unreadable value is never taken to mean free.</summary>
    Unknown,
    None,
    Incurred
}

/// <param name="ObservedAtUtc">When the provider says this cost was read; null when it did not say.</param>
public sealed record ProviderCost(
    ProviderCostState State, string? Summary = null, long? Bytes = null, DateTimeOffset? ObservedAtUtc = null);

public enum ProviderCandidateAvailability
{
    Unknown,
    Available,
    Conditional,
    Blocked
}

/// <summary>What a candidate needs before it may be acquired.</summary>
/// <param name="RequiresApproval">
/// True unless the provider explicitly said otherwise inside an <c>acquisition</c> object. Such a candidate is never
/// acquired without an administrator.
/// </param>
public sealed record ProviderCandidateAcquisition(
    bool RequiresApproval,
    ProviderCandidateAvailability Availability,
    string? Reason = null,
    ProviderCost? Cost = null,
    bool RequiresVip = false);

/// <summary>One thing an administrator may choose to approve.</summary>
/// <param name="AllowsCost">Whether choosing this permits a download that costs something, or whose cost is unreadable.</param>
/// <param name="Acknowledgement">When present, the administrator must accept this text separately.</param>
/// <param name="MaxCostBytes">The most that may be counted if this is chosen; null when the provider stated no number.</param>
/// <param name="Acknowledges">
/// The code of the hold this answers. Such a choice confirms one fact for an approval already given and grants nothing.
/// </param>
public sealed record ProviderApprovalAction(
    string Id,
    string Label,
    bool AllowsCost,
    ProviderCost? Cost,
    IReadOnlyList<string> Warnings,
    string? Acknowledgement,
    long? MaxCostBytes = null,
    string? Acknowledges = null);

/// <summary>The actions currently on offer for a waiting job. <see cref="OfferId"/> ties a choice to what was shown.</summary>
public sealed record ProviderApprovalOffer(
    string OfferId,
    IReadOnlyList<ProviderApprovalAction> Actions,
    string? Confirmation = null);

/// <summary>A page an administrator may open to carry out an external action. Never a download address.</summary>
public sealed record ProviderActionLink(Uri Uri, string? Label = null);

/// <summary>Whether the administrator may ask the provider to check again now.</summary>
public sealed record ProviderCheckOffer(bool Available, DateTimeOffset? AvailableAtUtc = null, int? Remaining = null);

public enum ProviderAuthorizationState
{
    None,

    /// <summary>Approved and not yet handed to the downloader.</summary>
    Active,

    /// <summary>Handed to the downloader.</summary>
    Submitted,

    /// <summary>The provider cannot yet say whether the download started. Also used for an unreadable state.</summary>
    Uncertain,
    Ended
}

/// <summary>The terms a job was created under, as its provider reports them.</summary>
public enum ProviderApprovalProfile
{
    /// <summary>An approval with a limited life. Also every provider that reports no profile.</summary>
    Finite,

    /// <summary>An approval that stays until it is used or withdrawn.</summary>
    Persistent,

    /// <summary>Reported but not recognised: it grants nothing a persistent approval would.</summary>
    Unreadable
}

/// <summary>
/// Why an approval cannot proceed yet. A hold that could not be read has no <see cref="Code"/> or
/// <see cref="Automatic"/>, and stays a hold.
/// </summary>
public sealed record ProviderAuthorizationHold(
    string? Code = null, string? Message = null, bool? Automatic = null, DateTimeOffset? SinceUtc = null);

public sealed record ProviderAuthorization(
    ProviderAuthorizationState State,
    string? ActionId = null,
    bool? AllowsCost = null,
    DateTimeOffset? ApprovedAtUtc = null,
    DateTimeOffset? ExpiresAtUtc = null,
    ProviderApprovalProfile Profile = ProviderApprovalProfile.Finite,
    long? MaxCostBytes = null,
    ProviderAuthorizationHold? Hold = null)
{
    /// <summary>Whether other automatic downloads of the same requested format must wait for this one.</summary>
    public bool HoldsFormat => State is ProviderAuthorizationState.Active or ProviderAuthorizationState.Uncertain;
}

/// <summary>One entry of the provider's append-only record of a job's approvals and what followed.</summary>
public sealed record ProviderJobEvent(
    string Id,
    DateTimeOffset AtUtc,
    string Type,
    string? Origin = null,
    string? ActionId = null,
    bool? AllowsCost = null,
    bool? Acknowledged = null,
    ProviderCost? Cost = null,
    ProviderCost? ObservedCost = null,
    string? Message = null)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>An administrator's choice. Repeating the same job, offer and action never approves a second time.</summary>
public sealed record ProviderApprovalRequest(string OfferId, string ActionId, bool Confirmed, bool Acknowledged);

public enum ProviderApprovalResultKind
{
    /// <summary>The provider accepted the command. <see cref="ProviderApprovalResult.Status"/> is the job as it now stands.</summary>
    Applied,

    /// <summary>The provider definitely did not apply the command.</summary>
    Refused,

    /// <summary>Not applied; it may be asked again later.</summary>
    Throttled
}

/// <summary>
/// The definite answer to an approval or check. A command whose outcome is not known (no answer, a server error, an
/// unreadable success response) is not a result: it throws, and the caller must assume it may have been applied.
/// </summary>
public sealed record ProviderApprovalResult(
    ProviderApprovalResultKind Kind,
    ExternalProviderJobStatus? Status = null,
    string? Code = null,
    string? Message = null,
    int? RetryAfterSeconds = null);
