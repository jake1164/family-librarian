using System.Text.Json;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Policy;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Acquisition;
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
/// Decides whether an automatic download may start for a format while a restricted source may hold a better-governed
/// copy. Only the global "ask me when a restricted copy exists" switch and what the eligible restricted sources found
/// matter; an uncertain, unrelated, blocked or declined result never holds anything. Every automatic path asks it:
/// the built-in sources, the external-provider rechecks (single copies and multipart sets) and a requester's saved
/// preferences. A copy an administrator chooses is not an automatic download and never asks.
/// </summary>
public sealed class RestrictedCopyGate(
    IAcquisitionPolicySettingsStore policy,
    IExternalProviderStore providers,
    ISupervisedSearchStore searches,
    IWorkLookup workLookup,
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

        var eligible = (await providers.ListEnabledSnapshotsAsync(cancellationToken)).Where(SupervisedSearchRules.IsSearchable).ToArray();
        if (eligible.Length == 0)
        {
            // Nothing is, or can be, searched: ordinary fulfillment runs on its own schedule with no wait.
            return RestrictedCopyGateDecision.Proceed;
        }

        var cycle = CycleOf(request);
        var records = await searches.ListForFormatAsync(format.Id, cycle, cancellationToken);

        // The administrator let the ordinary copy download for this request cycle. That is a decision about the format,
        // not about the source that happened to have answered, so a source that answers later cannot undo it, and
        // neither can one that has since been switched off.
        if (records.Any(record => record.ReleasedAtUtc is not null))
        {
            return RestrictedCopyGateDecision.Proceed;
        }

        var waiting = false;
        var usableCopy = false;
        string? requestedLanguage = null;
        var languageRead = false;
        foreach (var provider in eligible)
        {
            // A source known to be unable to search will not answer; it is the same as one that found nothing.
            if (ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(provider))
            {
                continue;
            }

            var record = records.FirstOrDefault(item => item.ExternalProviderId == provider.Id);
            // A source that became searchable after the request began is waited for from then, not from the request.
            var waitsUntil = (provider.FallbackSearchEnabledAtUtc is { } since && since > cycle ? since : cycle) + MaximumSearchWait;

            // Never answered, or being searched again because the source changed: nothing to act on yet.
            if (record is null || record.IsStale(provider.FallbackSearchEnabledAtUtc) ||
                record is { CompletedAtUtc: null, FailedAttempts: 0 })
            {
                waiting |= clock.UtcNow < waitsUntil;
                continue;
            }

            // A failed search is "search failed": the ordinary copy is not held back for it.
            if (record.CompletedAtUtc is null)
            {
                continue;
            }

            var candidates = ReadCandidates(record.CandidatesJson);
            // Older release-only records can carry a positive match flag from before the whole-title rule.
            // Keep them visible, but without a qualifying identifier they cannot decide an automatic hold.
            if (record.SearchedSourceEnabledAtUtc is null)
            {
                candidates = candidates.Where(candidate => !string.IsNullOrWhiteSpace(candidate.Title) ||
                    candidate.MatchBasis == nameof(Matching.BookMatchBasis.Identifier)).ToArray();
            }
            if (!languageRead && candidates.Any(candidate => candidate.SureMatch is null))
            {
                requestedLanguage = (await workLookup.FindAsync(request.WorkId, cancellationToken))?.Language;
                languageRead = true;
            }

            usableCopy |= HasUsableCopy(request, format, provider.ProviderId, candidates, requestedLanguage);
        }

        if (waiting)
        {
            return RestrictedCopyGateDecision.WaitForSearch;
        }

        return usableCopy ? RestrictedCopyGateDecision.HoldForAdministrator : RestrictedCopyGateDecision.Proceed;
    }

    /// <summary>
    /// Whether what a hold deferred should be looked at again now: the hold is gone, whether the administrator let the
    /// ordinary copy download, the setting was turned off, or the source that held it was switched off or stopped being
    /// eligible. A source still being waited for keeps it waiting. Only a lookup recorded as held is affected, so no
    /// unrelated retry schedule is shortened.
    /// </summary>
    public async Task<bool> HoldHasEndedAsync(
        BookRequest request, RequestFormat format, ProviderAttempt? latest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(format);
        return latest is { HeldForRestrictedCopy: true } &&
            await EvaluateAsync(request, format, cancellationToken) == RestrictedCopyGateDecision.Proceed;
    }

    internal async Task PreserveUnsearchedSourcesAsync(
        BookRequest request, RequestFormat format, CancellationToken cancellationToken)
    {
        if (request.RequiresManualFulfillment || format.Status != RequestFormatStatus.Requested ||
            request.Status is not (RequestStatus.PendingAcquisition or RequestStatus.NeedsReview))
        {
            return;
        }

        var eligible = (await providers.ListEnabledSnapshotsAsync(cancellationToken)).Where(SupervisedSearchRules.IsSearchable).ToArray();
        if (eligible.Length == 0)
        {
            return;
        }

        var cycle = CycleOf(request);
        var queued = (await searches.ListForFormatAsync(format.Id, cycle, cancellationToken))
            .Select(record => record.ExternalProviderId).ToHashSet();
        foreach (var provider in eligible.Where(provider => !queued.Contains(provider.Id)))
        {
            var pending = new SupervisedSearch(request.Id, format.Id, provider.Id, provider.ProviderId, cycle, clock.UtcNow);
            await searches.EnqueueIfMissingAsync(pending, cancellationToken);
        }
    }

    internal static DateTimeOffset CycleOf(BookRequest request) =>
        SupervisedSearchRules.CycleStartedAtUtc(
            request.RequestedAtUtc,
            request.StatusHistory.Select(entry => (entry.FromStatus, entry.ToStatus, entry.OccurredAtUtc)));

    internal static SupervisedCandidate[] ReadCandidates(string candidatesJson)
    {
        try
        {
            return JsonSerializer.Deserialize<SupervisedCandidate[]>(candidatesJson, CandidateJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// A sure match that the source does not block, in the work's language, and that nobody has ruled out for this
    /// request. A record written before the sure-match flag existed is judged by what it stored.
    /// </summary>
    internal static bool HasUsableCopy(
        BookRequest request, RequestFormat format, string providerId, IEnumerable<SupervisedCandidate> candidates,
        string? requestedLanguage) =>
        candidates.Any(candidate =>
            (candidate.SureMatch ?? RestrictedCopyMatch.WasSureWhenStored(candidate, requestedLanguage)) &&
            !RestrictedCopyMatch.IsBlocked(candidate.Availability) &&
            !request.DeclinedCandidates.Any(declined =>
                declined.RequestFormatId == format.Id &&
                string.Equals(declined.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(declined.ProviderResultId, candidate.ProviderResultId, StringComparison.Ordinal)));
}
