using System.Text.Json;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Policy;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>What an ordinary download of one requested format should do about restricted-source copies.</summary>
public enum RestrictedCopyGateDecision
{
    /// <summary>Nothing about restricted sources stands in the way.</summary>
    Proceed,

    /// <summary>A restricted source has not answered this request's search yet; ask again shortly.</summary>
    WaitForSearch,

    /// <summary>A usable restricted copy exists, so an administrator chooses before anything downloads.</summary>
    HoldForAdministrator
}

/// <summary>
/// Decides whether an ordinary (unrestricted) automatic download may start for a format while a restricted source
/// may hold a better-governed copy. Only the global "ask me when a restricted copy exists" switch and what the
/// restricted search found matter; an uncertain, unrelated, blocked or declined result never holds anything.
/// </summary>
public sealed class RestrictedCopyGate(
    IAcquisitionPolicySettingsStore policy,
    IExternalProviderStore providers,
    ISupervisedSearchStore searches,
    IClock clock)
{
    /// <summary>
    /// The longest an ordinary download waits for a restricted source's first answer. A search takes seconds, so this
    /// only matters when the search cannot run at all (for example the source is rate limited); it must never keep
    /// a book from downloading for good.
    /// </summary>
    public static readonly TimeSpan MaximumSearchWait = TimeSpan.FromMinutes(30);

    private static readonly JsonSerializerOptions CandidateJson = new(JsonSerializerDefaults.Web);

    public async Task<RestrictedCopyGateDecision> EvaluateAsync(
        BookRequest request, RequestFormat format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(format);

        var settings = await policy.FindAsync(cancellationToken);
        if (settings is { AskWhenRestrictedCopyExists: false })
        {
            return RestrictedCopyGateDecision.Proceed;
        }

        var cycle = SupervisedSearchRules.CycleStartedAtUtc(
            request.RequestedAtUtc,
            request.StatusHistory.Select(entry => (entry.FromStatus, entry.ToStatus, entry.OccurredAtUtc)));
        var waiting = false;
        foreach (var provider in (await providers.ListEnabledAsync(cancellationToken)).Where(SupervisedSearchRules.IsSearchable))
        {
            // A source known to be unable to search will not answer; it is the same as one that found nothing.
            if (ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(provider))
            {
                continue;
            }

            var record = await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken);
            if (record is null || record is { CompletedAtUtc: null, FailedAttempts: 0 })
            {
                waiting |= clock.UtcNow < cycle + MaximumSearchWait;
                continue;
            }

            // A failed search is "search failed": the ordinary copy is not held back for it.
            if (record.CompletedAtUtc is null || record.ReleasedAtUtc is not null)
            {
                continue;
            }

            if (HasUsableCopy(request, format, provider.ProviderId, record.CandidatesJson))
            {
                return RestrictedCopyGateDecision.HoldForAdministrator;
            }
        }

        return waiting ? RestrictedCopyGateDecision.WaitForSearch : RestrictedCopyGateDecision.Proceed;
    }

    /// <summary>
    /// Whether an administrator let the ordinary copy download after <paramref name="since"/>. A held source was last
    /// looked at before that, and its own schedule may be a day away; this makes it due at once.
    /// </summary>
    public async Task<bool> ReleasedAfterAsync(
        BookRequest request, RequestFormat format, DateTimeOffset since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(format);
        var cycle = SupervisedSearchRules.CycleStartedAtUtc(
            request.RequestedAtUtc,
            request.StatusHistory.Select(entry => (entry.FromStatus, entry.ToStatus, entry.OccurredAtUtc)));
        foreach (var provider in (await providers.ListEnabledAsync(cancellationToken)).Where(SupervisedSearchRules.IsSearchable))
        {
            var record = await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken);
            if (record is { ReleasedAtUtc: { } released } && released > since)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A sure title-and-author match that the source does not block, and that nobody has ruled out for this request.
    /// </summary>
    internal static bool HasUsableCopy(BookRequest request, RequestFormat format, string providerId, string candidatesJson)
    {
        SupervisedCandidate[] candidates;
        try
        {
            candidates = JsonSerializer.Deserialize<SupervisedCandidate[]>(candidatesJson, CandidateJson) ?? [];
        }
        catch (JsonException)
        {
            return false;
        }

        return candidates.Any(candidate =>
            candidate.SureMatch &&
            !string.Equals(candidate.Availability, nameof(ProviderCandidateAvailability.Blocked), StringComparison.Ordinal) &&
            !request.DeclinedCandidates.Any(declined =>
                declined.RequestFormatId == format.Id &&
                string.Equals(declined.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(declined.ProviderResultId, candidate.ProviderResultId, StringComparison.Ordinal)));
    }
}
