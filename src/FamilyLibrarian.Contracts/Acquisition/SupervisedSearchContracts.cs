namespace FamilyLibrarian.Contracts.Acquisition;

// Administrator-only: none of this is part of any requester response.

/// <param name="Available">Whether any source is set up for supervised searches.</param>
public sealed record SupervisedSearchResponse(bool Available, IReadOnlyList<SupervisedFormatResponse> Formats);

/// <param name="HeldForAdministrator">
/// Whether an ordinary automatic download of this format is waiting for the administrator because a usable restricted
/// copy was found and the "ask me when a restricted copy exists" setting is on.
/// </param>
public sealed record SupervisedFormatResponse(
    Guid RequestFormatId,
    string MediaType,
    bool CanSearch,
    IReadOnlyList<SupervisedSourceResponse> Sources,
    bool HeldForAdministrator = false);

/// <param name="CanRequest">Whether the source is still set up, so that its copies can be requested.</param>
public sealed record SupervisedSourceResponse(
    string ProviderId,
    string ProviderName,
    DateTimeOffset? SearchedAtUtc,
    string? Error,
    DateTimeOffset? NextAttemptAtUtc,
    bool CanRequest,
    IReadOnlyList<SupervisedCandidateResponse> Candidates);

/// <summary>A copy as the source described it when it was found. Every text field is the source's own.</summary>
public sealed record SupervisedCandidateResponse(
    string ProviderResultId,
    string Title,
    string? Author,
    string? ReleaseName,
    string? Format,
    string? Language,
    long? SizeBytes,
    string? MatchBasis,
    string? ReleaseConcern,
    string? InspectionUri,
    string? SourceSummary,
    bool RequiresApproval,
    string Availability,
    string? Reason,
    string? CostState,
    string? CostSummary,
    long? CostBytes,
    bool InspectionRestricted = false,
    DateTimeOffset? CostObservedAtUtc = null,
    bool RequiresVip = false);
