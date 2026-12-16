using System.Security.Cryptography;
using System.Text.Json;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Concurrency;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Searches the sources a provider reserves for use after normal options (docs/04 §6) and keeps what they offer for an
/// administrator. It never downloads anything, never changes a request's status, and shares none of the requester's
/// review queue, so a requester can neither see nor choose what it finds.
/// </summary>
/// <remarks>
/// An automatic search is made for every actual request, once per source, requested format and request cycle, at
/// the next background pass after the request is made. It does not wait for the normal sources, a grace period, an
/// open question or a copy already waiting for review: a restricted source is always asked, and what it finds is
/// shown. Browsing and catalog searches never reach it; only this service sends the fallback search.
/// </remarks>
public sealed class SupervisedSearchService(
    IRequestRepository requests,
    ISupervisedSearchStore searches,
    IExternalProviderStore providers,
    ExternalCandidateAvailabilityChecker candidateChecker,
    IProviderAcquisitionJobStore providerJobs,
    IWorkLookup workLookup,
    AcquisitionWorkflowGate workflows,
    AcquisitionAdmissionService admission,
    RestrictedCopyGate gate,
    NotificationService notifications,
    IAuditWriter audit,
    IClock clock)
{
    public const int MaximumCandidates = 20;

    // A household's open requests. Oldest first; every one is looked at on each pass, and looking costs no search.
    private const int RequestBatchSize = 500;
    private const int RetryBatchSize = 100;
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions CandidateJson = new(JsonSerializerDefaults.Web);
    private static readonly KeyedAsyncLock<Guid> FormatLock = new();

    /// <summary>The automatic pass. Returns how many searches it made.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        var supervised = await ListSupervisedProvidersAsync(cancellationToken);
        if (supervised.Length == 0)
        {
            return 0;
        }

        var pending = await requests.ListPendingForAutomaticFulfillmentAsync(
            RequestBatchSize, cancellationToken, includeNeedsReview: true, includeProviderDisagreementReviews: true,
            includeSpentBudgetReviews: true,
            excludedFormatIds: await admission.ListCapacityDeferredFormatIdsAsync(cancellationToken));
        var made = 0;
        foreach (var request in pending)
        {
            var cycle = CycleStartedAtUtc(request);
            foreach (var format in request.Formats.Where(format => IsOpenForAutomaticSearch(request, format)))
            {
                foreach (var provider in supervised)
                {
                    var record = await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken);
                    if (record is not null && !record.IsDue(clock.UtcNow) && !record.IsStale(provider.FallbackSearchEnabledAtUtc) ||
                        ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(provider))
                    {
                        continue;
                    }

                    // Finding a copy is not downloading one, so a source that failed is still retried (within its bounds)
                    // whatever else has happened. Only a first or refreshed search stops when a copy is already
                    // received or approved, or when there is no room to take the format back.
                    var isRetry = record is { CompletedAtUtc: null, FailedAttempts: > 0 };
                    if (!isRetry &&
                        (await requests.HasAcquiredArtifactAsync(format.Id, cancellationToken) ||
                            await ProviderFormatHolds.IsHeldAsync(providerJobs, format.Id, clock.UtcNow, cancellationToken) ||
                            !await admission.HasRoomToResumeAsync(format, cancellationToken)))
                    {
                        break;
                    }

                    if (!await CanStartDiscoveryAsync(format.Id, cancellationToken))
                    {
                        break;
                    }

                    if (await SearchAsync(request, format, provider, cycle, false, cancellationToken))
                    {
                        made++;
                    }
                }
            }
        }

        return made + await ProcessDeferredSearchesAsync(supervised, cancellationToken);
    }

    /// <summary>
    /// Completes discovery when an ordinary copy arrived first and retries errors within the same bounds.
    /// </summary>
    private async Task<int> ProcessDeferredSearchesAsync(ExternalProvider[] supervised, CancellationToken cancellationToken)
    {
        var searchable = supervised.Where(provider => !ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(provider))
            .ToDictionary(provider => provider.Id);
        var made = 0;
        foreach (var due in await searches.ListDeferredSearchesDueAsync(
            searchable.Keys, clock.UtcNow, RetryBatchSize, cancellationToken))
        {
            var request = await requests.FindRequestForAdminAsync(due.RequestId, cancellationToken);
            var format = request?.Formats.FirstOrDefault(candidate => candidate.Id == due.RequestFormatId);
            if (request is null || format is null ||
                request.Status is RequestStatus.Cancelled or RequestStatus.NotAvailable ||
                format.Status is RequestFormatStatus.Cancelled or RequestFormatStatus.NotAvailable ||
                CycleStartedAtUtc(request) != due.CycleStartedAtUtc)
            {
                continue;
            }

            if (await CanStartDiscoveryAsync(format.Id, cancellationToken) &&
                await SearchAsync(request, format, searchable[due.ExternalProviderId], due.CycleStartedAtUtc, false, cancellationToken))
            {
                made++;
            }
        }

        return made;
    }

    private async Task<bool> CanStartDiscoveryAsync(Guid formatId, CancellationToken cancellationToken)
    {
        // Confirm the queue can accept work. The discovery worker and format lock bound the lookup itself, so a slow
        // search does not reserve an ordinary download slot.
        using var slot = await workflows.TryStartAsync(formatId, cancellationToken);
        return slot.Granted;
    }

    /// <summary>Records discovery for new formats in the request transaction, even if an ordinary copy arrives first.</summary>
    public async Task QueueAsync(
        BookRequest request, IReadOnlyCollection<RequestMediaType> mediaTypes, CancellationToken cancellationToken)
    {
        if (request.RequiresManualFulfillment || mediaTypes.Count == 0)
        {
            return;
        }

        var supervised = await ListSupervisedProvidersAsync(cancellationToken);
        var cycle = CycleStartedAtUtc(request);
        foreach (var format in request.Formats.Where(format => mediaTypes.Contains(format.MediaType)))
        {
            foreach (var provider in supervised)
            {
                // A format put back while the request was still open keeps its cycle, and the search already made in it.
                if (await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken) is null)
                    searches.Add(new SupervisedSearch(request.Id, format.Id, provider.Id, provider.ProviderId, cycle, clock.UtcNow));
            }
        }
    }

    /// <summary>
    /// An administrator searches now, without waiting for the normal sources. Every enabled source that allows it is
    /// asked once, including one whose automatic search already finished.
    /// </summary>
    public async Task<SupervisedSearchNowOutcome> SearchNowAsync(
        Guid requestId, Guid requestFormatId, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        var format = request?.Formats.FirstOrDefault(format => format.Id == requestFormatId);
        if (request is null || format is null)
        {
            return SupervisedSearchNowOutcome.NotFound;
        }

        if (request.Status is not (RequestStatus.PendingAcquisition or RequestStatus.NeedsReview) ||
            format.Status != RequestFormatStatus.Requested ||
            await requests.HasAcquiredArtifactAsync(format.Id, cancellationToken))
        {
            return SupervisedSearchNowOutcome.NotWanted;
        }

        var supervised = await ListSupervisedProvidersAsync(cancellationToken);
        if (supervised.Length == 0)
        {
            return SupervisedSearchNowOutcome.NoSource;
        }

        var cycle = CycleStartedAtUtc(request);
        foreach (var provider in supervised)
        {
            await SearchAsync(request, format, provider, cycle, true, cancellationToken);
        }

        await audit.WriteAsync(
            AuditActions.SupervisedSearchRequested, AuditSubjectTypes.BookRequest, request.Id.ToString(),
            new { RequestFormatId = format.Id, Providers = supervised.Select(provider => provider.ProviderId).ToArray() },
            cancellationToken);
        return SupervisedSearchNowOutcome.Searched;
    }

    /// <summary>
    /// An administrator chooses not to wait for what the restricted searches found, so an ordinary copy may download.
    /// Nothing is deleted: the copies stay listed and can still be chosen. The release belongs to the format for this
    /// request cycle: a source that answers later, or is searched again, cannot hold the format again.
    /// </summary>
    public async Task<SupervisedSearchNowOutcome> ReleaseHoldAsync(
        Guid requestId, Guid requestFormatId, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        var format = request?.Formats.FirstOrDefault(format => format.Id == requestFormatId);
        if (request is null || format is null)
        {
            return SupervisedSearchNowOutcome.NotFound;
        }

        if (await gate.EvaluateAsync(request, format, cancellationToken) != RestrictedCopyGateDecision.HoldForAdministrator)
        {
            return SupervisedSearchNowOutcome.NotWanted;
        }

        var cycle = CycleStartedAtUtc(request);
        var released = new List<string>();
        // Found one by one, as tracked records: the list the overview reads is not tracked and could not be saved.
        // Every source that has answered, including one that has since been switched off, so the release outlives it.
        foreach (var provider in await providers.ListAsync(cancellationToken))
        {
            var record = await searches.FindAsync(requestFormatId, provider.Id, cycle, cancellationToken);
            if (record is { CompletedAtUtc: not null, ReleasedAtUtc: null })
            {
                record.ReleaseHold(clock.UtcNow);
                released.Add(record.ProviderId);
            }
        }

        if (released.Count == 0)
        {
            return SupervisedSearchNowOutcome.NotWanted;
        }

        await searches.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(
            AuditActions.SupervisedHoldReleased, AuditSubjectTypes.BookRequest, request.Id.ToString(),
            new { RequestFormatId = requestFormatId, Providers = released },
            cancellationToken);
        return SupervisedSearchNowOutcome.Searched;
    }

    /// <summary>What the current cycle's searches found, for an administrator.</summary>
    public async Task<SupervisedSearchOverview?> GetOverviewAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return null;
        }

        var supervised = await ListSupervisedProvidersAsync(cancellationToken);
        var names = (await providers.ListAsync(cancellationToken)).ToDictionary(provider => provider.Id, provider => provider.DisplayName);
        var cycle = CycleStartedAtUtc(request);
        var records = (await searches.ListForRequestAsync(requestId, cancellationToken))
            .Where(record => record.CycleStartedAtUtc == cycle)
            .ToArray();
        var wanted = request.Status is RequestStatus.PendingAcquisition or RequestStatus.NeedsReview;
        var held = new HashSet<Guid>();
        foreach (var format in request.Formats.Where(format => wanted && format.Status == RequestFormatStatus.Requested))
        {
            if (await gate.EvaluateAsync(request, format, cancellationToken) == RestrictedCopyGateDecision.HoldForAdministrator)
            {
                held.Add(format.Id);
            }
        }

        return new SupervisedSearchOverview(
            supervised.Length > 0,
            request.Formats.Select(format => new SupervisedFormatOverview(
                format.Id,
                format.MediaType,
                wanted && supervised.Length > 0 && format.Status == RequestFormatStatus.Requested,
                held.Contains(format.Id),
                records.Where(record => record.RequestFormatId == format.Id)
                    .Select(record => new SupervisedSourceOverview(
                        record.ProviderId,
                        record.ExternalProviderId,
                        names.GetValueOrDefault(record.ExternalProviderId, record.ProviderId),
                        record.CompletedAtUtc,
                        record.LastError,
                        record.NextAttemptAtUtc,
                        // Results are acted on only while the source is still allowed to be searched this way; what a
                        // source that is not allowed any more found stays readable.
                        supervised.Any(provider => provider.Id == record.ExternalProviderId &&
                            !record.IsStale(provider.FallbackSearchEnabledAtUtc)),
                        RestrictedCopyGate.ReadCandidates(record.CandidatesJson)))
                    // An eligible source that has not answered yet is listed, so every source can be seen.
                    .Concat(wanted && format.Status == RequestFormatStatus.Requested
                        ? supervised.Where(provider => records.All(record =>
                                record.RequestFormatId != format.Id || record.ExternalProviderId != provider.Id))
                            .Select(provider => new SupervisedSourceOverview(
                                provider.ProviderId, provider.Id, provider.DisplayName, null, null, null, true, []))
                        : [])
                    .OrderBy(source => source.ProviderName, StringComparer.OrdinalIgnoreCase)
                    .ToArray()))
                .ToArray());
    }

    /// <summary>
    /// When the request last entered the acquisition queue from outside it: when it was made, or asked for again after
    /// being cancelled or closed. Coming back from a review is not a new cycle.
    /// </summary>
    internal static DateTimeOffset CycleStartedAtUtc(BookRequest request) =>
        SupervisedSearchRules.CycleStartedAtUtc(
            request.RequestedAtUtc, request.StatusHistory.Select(entry => (entry.FromStatus, entry.ToStatus, entry.OccurredAtUtc)));

    /// <summary>
    /// Whether this format is still wanted and nothing has been received for it. Nothing else holds the search back:
    /// not an open question, not a copy already waiting for review, and not the normal sources' progress. It only
    /// searches; it never downloads, so there is nothing for those to protect.
    /// </summary>
    private static bool IsOpenForAutomaticSearch(BookRequest request, RequestFormat format) =>
        !request.RequiresManualFulfillment &&
        request.Status is RequestStatus.PendingAcquisition or RequestStatus.NeedsReview &&
        format.Status == RequestFormatStatus.Requested;

    private async Task<ExternalProvider[]> ListSupervisedProvidersAsync(CancellationToken cancellationToken) =>
        (await providers.ListEnabledSnapshotsAsync(cancellationToken))
            .Where(SupervisedSearchRules.IsSearchable)
            .ToArray();

    private async Task<bool> SearchAsync(
        BookRequest request, RequestFormat format, ExternalProvider provider, DateTimeOffset cycle,
        bool administratorInitiated, CancellationToken cancellationToken)
    {
        // One search of a format at a time, so the background pass and an administrator cannot both add its record.
        using var reservation = await FormatLock.AcquireAsync(format.Id, cancellationToken);
        var record = await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken);
        if (record is not null)
        {
            await searches.ReloadAsync(record, cancellationToken);
            var stale = record.IsStale(provider.FallbackSearchEnabledAtUtc);
            if (!administratorInitiated && !record.IsDue(clock.UtcNow) && !stale)
            {
                return false;
            }

            // The source was switched back on since this was settled: what it holds may be out of date, so the search
            // begins again in the same record. The old answer stays readable until the new one replaces it.
            if (stale)
            {
                record.Restart(clock.UtcNow);
            }
        }

        var work = await workLookup.FindAsync(request.WorkId, cancellationToken);
        if (work is null)
        {
            return false;
        }

        if (record is null)
        {
            var pending = new SupervisedSearch(request.Id, format.Id, provider.Id, provider.ProviderId, cycle, clock.UtcNow);
            await searches.EnqueueIfMissingAsync(pending, cancellationToken);
            record = await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken);
            if (record is null)
            {
                return false;
            }
        }

        record.RecordSearchConfiguration(provider.FallbackSearchEnabledAtUtc);
        var identity = new BookIdentity(
            work.Title, work.PrimaryAuthor, work.Isbn13s, work.Authors, work.Series, work.Language,
            work.PublicationYear, work.Publisher, work.AlternateTitles);
        var found = 0;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(SearchTimeout);
            // The base search only: no planned variants and no model-suggested query ever reaches these sources.
            var options = await candidateChecker.SearchVariantAsync(
                provider, identity, format.MediaType, SearchVariantPlanner.BaseVariant(identity), limit.Token,
                administratorInitiated, fallback: true);
            if (options is PartialSearchResults<FulfillmentOption> && options.Count == 0)
            {
                record.Fail("The source could not search everything and returned nothing.", RetryDelay, clock.UtcNow);
            }
            else
            {
                var candidates = Choose(request, format, provider, options, work.Language);
                found = candidates.Length;
                record.Complete(JsonSerializer.Serialize(candidates, CandidateJson), found, clock.UtcNow);
            }
        }
        catch (ExternalProviderRateLimitedException limited)
        {
            var wait = limited.RetryAfter is { } asked && asked > RetryDelay ? asked : RetryDelay;
            record.Fail("The source asked to be searched later.", wait, clock.UtcNow);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            record.Fail("The source search timed out.", RetryDelay, clock.UtcNow);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or ExternalProviderProtocolException
                or JsonException or InvalidOperationException or CryptographicException)
        {
            // The exception's own message can carry the provider's address, so it is not stored.
            record.Fail("The source could not be searched.", RetryDelay, clock.UtcNow);
        }

        await searches.SaveChangesAsync(cancellationToken);
        if (found > 0 && !administratorInitiated)
        {
            await notifications.RecordSupervisedCopiesFoundAsync(request.Id, work.Title, cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// Single releases that could be the requested book, best first. Copies already declined or already failed for this
    /// request are left out, as are parts of a multi-part set, which one approval cannot cover.
    /// </summary>
    private static SupervisedCandidate[] Choose(
        BookRequest request, RequestFormat format, ExternalProvider provider, IReadOnlyList<FulfillmentOption> options,
        string? requestedLanguage)
    {
        var exclusions = ExternalCandidateExclusions.From(request.DeclinedCandidates, provider.ProviderId, format.Id);
        return CandidateConfidence.Rank(
                options.Where(option => !exclusions.Excludes(option) &&
                    option.AudiobookPart is not { Total: > 1 } &&
                    option.IdentityAssessment?.Decision != WorkIdentityDecision.Mismatch),
                format.MediaType)
            .Take(MaximumCandidates)
            .Select(option => new SupervisedCandidate(
                option.ProviderResultId,
                option.Title ?? string.Empty,
                option.Author,
                option.ReleaseName,
                option.Format,
                option.Language,
                option.SizeBytes,
                option.MatchBasis?.ToString(),
                option.ReleaseConcern,
                option.AdminInspectionUri?.ToString(),
                option.AdminSourceSummary,
                option.RequiresApproval,
                (option.AcquisitionTerms?.Availability ?? ProviderCandidateAvailability.Unknown).ToString(),
                option.AcquisitionTerms?.Reason,
                option.AcquisitionTerms?.Cost?.State.ToString(),
                option.AcquisitionTerms?.Cost?.Summary,
                option.AcquisitionTerms?.Cost?.Bytes,
                option.AcquisitionTerms?.Cost?.ObservedAtUtc,
                // Whether it may hold an ordinary download back. Uncertain results are listed all the same.
                RestrictedCopyMatch.IsSure(option, requestedLanguage),
                option.AcquisitionTerms?.RequiresVip ?? false))
            .ToArray();
    }
}

public enum SupervisedSearchNowOutcome
{
    Searched,
    NotFound,
    NotWanted,
    NoSource
}

/// <summary>A copy a supervised search offered, as it was then. Acquiring it re-checks it with the source.</summary>
public sealed record SupervisedCandidate(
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
    DateTimeOffset? CostObservedAtUtc = null,
    bool? SureMatch = null,
    bool RequiresVip = false);

public sealed record SupervisedSearchOverview(bool Available, IReadOnlyList<SupervisedFormatOverview> Formats);

public sealed record SupervisedFormatOverview(
    Guid RequestFormatId, RequestMediaType MediaType, bool CanSearch, bool HeldForAdministrator,
    IReadOnlyList<SupervisedSourceOverview> Sources);

public sealed record SupervisedSourceOverview(
    string ProviderId, Guid RegistrationId, string ProviderName, DateTimeOffset? CompletedAtUtc, string? Error,
    DateTimeOffset? NextAttemptAtUtc, bool CanRequest, IReadOnlyList<SupervisedCandidate> Candidates);
