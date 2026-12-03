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
/// An automatic search is made only for an actual request, once per source, requested format and request cycle. It is
/// due at once when the normal sources have nothing left to try, or none is configured. While any of them is still
/// inconclusive (unavailable, failing, unfinished or not yet asked), it is due when the source's grace period has
/// passed. The grace rule reads no source state, so a slow, failing, weekly or never-ready source cannot hold a
/// search back past it.
/// </remarks>
public sealed class SupervisedSearchService(
    IRequestRepository requests,
    ISupervisedSearchStore searches,
    IExternalProviderStore providers,
    IEnumerable<IAutomaticDirectAcquisitionProvider> builtInProviders,
    ExternalCandidateAvailabilityChecker candidateChecker,
    IProviderAcquisitionJobStore providerJobs,
    IProviderAttemptRepository attempts,
    IWorkLookup workLookup,
    AcquisitionWorkflowGate workflows,
    AcquisitionAdmissionService admission,
    NotificationService notifications,
    IAuditWriter audit,
    IClock clock)
{
    public const int MaximumCandidates = 20;

    // A household's open requests. Oldest first; every one is looked at on each pass, and looking costs no search.
    private const int RequestBatchSize = 500;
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
        var reachable = await ListReachableSourceIdsAsync(cancellationToken);
        var made = 0;
        foreach (var request in pending)
        {
            var cycle = CycleStartedAtUtc(request);
            foreach (var format in request.Formats.Where(format => IsOpenForAutomaticSearch(request, format, reachable)))
            {
                foreach (var provider in supervised)
                {
                    var record = await searches.FindAsync(format.Id, provider.Id, cycle, cancellationToken);
                    if (record is not null && !record.IsDue(clock.UtcNow) ||
                        !await IsTimeToSearchAsync(request, format, provider, cycle, cancellationToken) ||
                        ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(provider))
                    {
                        continue;
                    }

                    // A copy already received, or one already approved, leaves nothing to look for.
                    if (await requests.HasAcquiredArtifactAsync(format.Id, cancellationToken) ||
                        await ProviderFormatHolds.IsHeldAsync(providerJobs, format.Id, clock.UtcNow, cancellationToken) ||
                        !await admission.HasRoomToResumeAsync(format, cancellationToken))
                    {
                        break;
                    }

                    // The queue pause and the workflow limit apply to this as to any other search.
                    using var slot = await workflows.TryStartAsync(format.Id, cancellationToken);
                    if (!slot.Granted)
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

        return made;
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

        return new SupervisedSearchOverview(
            supervised.Length > 0,
            request.Formats.Select(format => new SupervisedFormatOverview(
                format.Id,
                format.MediaType,
                wanted && supervised.Length > 0 && format.Status == RequestFormatStatus.Requested,
                records.Where(record => record.RequestFormatId == format.Id)
                    .Select(record => new SupervisedSourceOverview(
                        record.ProviderId,
                        names.GetValueOrDefault(record.ExternalProviderId, record.ProviderId),
                        record.CompletedAtUtc,
                        record.LastError,
                        record.NextAttemptAtUtc,
                        // Results are acted on only while the source is still allowed to be searched this way.
                        supervised.Any(provider => provider.Id == record.ExternalProviderId),
                        JsonSerializer.Deserialize<SupervisedCandidate[]>(record.CandidatesJson, CandidateJson) ?? []))
                    .OrderBy(source => source.ProviderName, StringComparer.OrdinalIgnoreCase)
                    .ToArray()))
                .ToArray());
    }

    /// <summary>
    /// When the request last entered the acquisition queue from outside it: when it was made, or asked for again after
    /// being cancelled or closed. Coming back from a review is not a new cycle.
    /// </summary>
    internal static DateTimeOffset CycleStartedAtUtc(BookRequest request) =>
        request.StatusHistory
            .Where(entry => entry.ToStatus == RequestStatus.PendingAcquisition &&
                entry.FromStatus is not (RequestStatus.NeedsReview or RequestStatus.PendingAcquisition))
            .Select(entry => (DateTimeOffset?)entry.OccurredAtUtc)
            .Max() ?? request.RequestedAtUtc;

    /// <summary>
    /// A person's open decision about this format holds an automatic search: an unanswered requester question, or a
    /// normal copy somebody can still choose. A review record alone does not, and neither does a used-up attempt
    /// budget or a failed download or check; those leave nothing to decide on, and nothing here discards a choice that
    /// is still open.
    /// </summary>
    private static bool IsOpenForAutomaticSearch(
        BookRequest request, RequestFormat format, IReadOnlySet<string> reachableSourceIds) =>
        !request.RequiresManualFulfillment &&
        request.Status is RequestStatus.PendingAcquisition or RequestStatus.NeedsReview &&
        format.Status == RequestFormatStatus.Requested &&
        request.QuestionFormatId != format.Id &&
        !request.ReviewCandidates.Any(candidate => candidate.RequestFormatId == format.Id &&
            IsActionable(request, candidate, reachableSourceIds));

    /// <summary>
    /// A copy stored for review that a person could still take: its source is still there to fetch it from, and it has
    /// not since been ruled out.
    /// </summary>
    private static bool IsActionable(
        BookRequest request, RequestReviewCandidate candidate, IReadOnlySet<string> reachableSourceIds) =>
        reachableSourceIds.Contains(candidate.ProviderId) &&
        !request.DeclinedCandidates.Any(declined =>
            declined.RequestFormatId == candidate.RequestFormatId &&
            string.Equals(declined.ProviderId, candidate.ProviderId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(declined.ProviderResultId, candidate.ProviderResultId, StringComparison.Ordinal));

    /// <summary>The sources a stored copy can still be fetched from: built-in, enabled external, and a kept copy.</summary>
    private async Task<IReadOnlySet<string>> ListReachableSourceIdsAsync(CancellationToken cancellationToken)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AcquisitionQuestionService.ReservedProvider };
        ids.UnionWith(builtInProviders.Select(source => source.Id));
        ids.UnionWith((await providers.ListEnabledAsync(cancellationToken)).Select(source => source.ProviderId));
        return ids;
    }

    private async Task<bool> IsTimeToSearchAsync(
        BookRequest request, RequestFormat format, ExternalProvider provider, DateTimeOffset cycle,
        CancellationToken cancellationToken)
    {
        // The grace period only limits how long an inconclusive source is waited for.
        return clock.UtcNow >= cycle.AddMinutes(provider.InconclusiveSourceGraceMinutes) ||
            await NormalOptionsAreExhaustedAsync(request, format, cancellationToken);
    }

    /// <summary>
    /// Whether no normal source will get a usable copy of this format by itself any more. This is wider than "awaiting a
    /// source": that classification also frees capacity, so it is deliberately never given to a format with a failed
    /// download, whereas such a format can well have nothing left to try.
    /// </summary>
    private async Task<bool> NormalOptionsAreExhaustedAsync(
        BookRequest request, RequestFormat format, CancellationToken cancellationToken)
    {
        if (format.AwaitingSourceSinceUtc is not null)
        {
            return true;
        }

        var builtIn = new List<string>();
        foreach (var source in builtInProviders)
        {
            if (await source.IsSearchSourceAsync(format.MediaType, cancellationToken))
            {
                builtIn.Add(source.Id);
            }
        }

        var external = (await providers.ListEnabledAsync(cancellationToken))
            .Where(source => source.RecheckSchedule is ProviderRecheckSchedule.Daily or ProviderRecheckSchedule.Weekly)
            .ToArray();
        if (builtIn.Count == 0 && external.Length == 0)
        {
            return true;
        }

        // An unfinished download may still deliver the book.
        if ((await providerJobs.ListActiveForFormatAsync(format.Id, cancellationToken)).Count > 0)
        {
            return false;
        }

        // Answers from before the request last went into the queue no longer count: whoever put it back wants the
        // sources asked again.
        var queuedAt = request.StatusHistory
            .Where(entry => entry.ToStatus == RequestStatus.PendingAcquisition)
            .Select(entry => (DateTimeOffset?)entry.OccurredAtUtc)
            .Max() ?? request.RequestedAtUtc;
        var recorded = (await attempts.ListForRequestAsync(request.Id, cancellationToken))
            .Where(attempt => attempt.RequestFormatId == format.Id && attempt.AttemptedAtUtc >= queuedAt)
            .ToArray();
        // A review left by a failed download or check: nothing more is tried until a person acts, except a scheduled
        // source's occasional look for a better copy.
        var leftForLibrarian = format.AcquisitionFailedAtUtc is not null &&
            request.Status == RequestStatus.NeedsReview &&
            request.ReviewCategory is null or RequestReviewCategory.SecurityOrIdentityFailure;

        // A built-in source is never asked again about such a request, so one that answered this cycle is finished.
        var cycle = CycleStartedAtUtc(request);
        var answeredThisCycle = leftForLibrarian
            ? (await attempts.ListForRequestAsync(request.Id, cancellationToken))
                .Where(attempt => attempt.RequestFormatId == format.Id && attempt.AttemptedAtUtc >= cycle &&
                    attempt.Outcome is ProviderAttemptOutcome.CandidatesFound or ProviderAttemptOutcome.NoMatch or
                        ProviderAttemptOutcome.Submitted or ProviderAttemptOutcome.Acquired)
                .Select(attempt => attempt.ProviderId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];

        return builtIn.All(id => answeredThisCycle.Contains(id) || HasNothingLeft(recorded, id, leftForLibrarian)) &&
            external.All(source => HasNothingLeft(recorded, source.ProviderId, leftForLibrarian) ||
                request.CountAutomaticCandidateFailures(format.Id, source.ProviderId) >= source.AutomaticAttemptLimit &&
                recorded.Any(attempt => IsFrom(attempt, source.ProviderId)));
    }

    /// <summary>What the latest answer that settles anything says about one source.</summary>
    private static bool HasNothingLeft(
        IEnumerable<ProviderAttempt> recorded, string providerId, bool leftForLibrarian)
    {
        // A lookup that failed, was blocked or was paused settles nothing, so it takes back no earlier answer. A final
        // failed download does settle something: it has a job and nothing will retry it.
        var settled = recorded
            .Where(attempt => IsFrom(attempt, providerId))
            .Where(attempt => attempt.FoundNoEligibleSource || IsFinalDownloadFailure(attempt) || attempt.Outcome is
                not (ProviderAttemptOutcome.Failed or ProviderAttemptOutcome.Blocked or
                    ProviderAttemptOutcome.Paused or ProviderAttemptOutcome.Resumed))
            .MaxBy(attempt => attempt.AttemptedAtUtc);

        return settled is not null &&
            (settled.FoundNoEligibleSource ||
             // The caller has established that no usable copy is held, so what was delivered did not survive its checks.
             settled.Outcome == ProviderAttemptOutcome.Acquired ||
             // Left for a librarian with a failed download as the last real news: the next copy it was moving on to
             // does not exist, or nothing will try it.
             leftForLibrarian &&
                 (settled.Outcome == ProviderAttemptOutcome.Retrying || IsFinalDownloadFailure(settled)));
    }

    private static bool IsFrom(ProviderAttempt attempt, string providerId) =>
        string.Equals(attempt.ProviderId, providerId, StringComparison.OrdinalIgnoreCase);

    private static bool IsFinalDownloadFailure(ProviderAttempt attempt) =>
        attempt is { Outcome: ProviderAttemptOutcome.Failed, ProviderAcquisitionJobId: not null, NextEligibleCheckAtUtc: null };

    private async Task<ExternalProvider[]> ListSupervisedProvidersAsync(CancellationToken cancellationToken) =>
        (await providers.ListEnabledAsync(cancellationToken))
            .Where(provider => provider.FallbackSearchEnabled &&
                ProviderInteractionFeatures.SupportsFallbackSearch(provider))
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
            if (!administratorInitiated && !record.IsDue(clock.UtcNow))
            {
                return false;
            }
        }

        var work = await workLookup.FindAsync(request.WorkId, cancellationToken);
        if (work is null)
        {
            return false;
        }

        if (record is null)
        {
            record = new SupervisedSearch(request.Id, format.Id, provider.Id, provider.ProviderId, cycle, clock.UtcNow);
            searches.Add(record);
        }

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
                var candidates = Choose(request, format, provider, options);
                found = candidates.Length;
                record.Complete(JsonSerializer.Serialize(candidates, CandidateJson), found, clock.UtcNow);
            }
        }
        catch (ExternalProviderRateLimitedException limited)
        {
            var wait = limited.RetryAfter is { } asked && asked > RetryDelay ? asked : RetryDelay;
            record.Fail("The source asked to be searched later.", wait, clock.UtcNow);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or OperationCanceledException or ExternalProviderProtocolException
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
        BookRequest request, RequestFormat format, ExternalProvider provider, IReadOnlyList<FulfillmentOption> options)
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
                option.AcquisitionTerms?.Cost?.Bytes))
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
    long? CostBytes);

public sealed record SupervisedSearchOverview(bool Available, IReadOnlyList<SupervisedFormatOverview> Formats);

public sealed record SupervisedFormatOverview(
    Guid RequestFormatId, RequestMediaType MediaType, bool CanSearch, IReadOnlyList<SupervisedSourceOverview> Sources);

public sealed record SupervisedSourceOverview(
    string ProviderId, string ProviderName, DateTimeOffset? CompletedAtUtc, string? Error,
    DateTimeOffset? NextAttemptAtUtc, bool CanRequest, IReadOnlyList<SupervisedCandidate> Candidates);
