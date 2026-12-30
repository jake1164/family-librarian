using System.Text.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Persistence;

/// <summary>
/// Reads the stored facts behind <see cref="RequestFormatLifecycle"/> for a batch of requests and applies the result.
/// It only reads rows Family Librarian already holds: it never calls a provider, so an uncertain or unreported fact stays
/// unknown rather than being filled in.
/// </summary>
internal sealed class RequestFormatLifecycleLoader(AppDbContext database, IProviderRegistry providerRegistry)
{
    private static readonly JsonSerializerOptions CandidateJson = new(JsonSerializerDefaults.Web);

    /// <param name="administrator">
    /// True for the administrator's own views: the format then carries its attention and administrator wording. False
    /// collapses approval, hold, reconciliation and policy facts to generic requester wording and carries no attention.
    /// </param>
    public async Task<IReadOnlyList<BookRequestView>> ApplyAsync(
        IReadOnlyList<BookRequestView> requests, bool administrator, CancellationToken cancellationToken)
    {
        var open = requests
            .Where(request => request.Status is RequestStatus.PendingAcquisition or RequestStatus.NeedsReview)
            .ToArray();

        // A closed request has no lifecycle, except that a copy it asked a source for may still be waiting for that
        // source to confirm the withdrawal. That one fact is carried so an administrator can see and retry it.
        var closedFormatIds = requests
            .Where(request => !open.Contains(request))
            .SelectMany(request => request.Formats)
            .Select(format => format.Id)
            .ToArray();
        var withdrawing = closedFormatIds.Length == 0
            ? []
            : (await database.ProviderAcquisitionJobs
                .AsNoTracking()
                .Where(job => closedFormatIds.Contains(job.RequestFormatId) &&
                    job.WithdrawalState == ProviderJobWithdrawalState.Pending)
                .Select(job => job.RequestFormatId)
                .Distinct()
                .ToArrayAsync(cancellationToken)).ToHashSet();
        var withdrawn = requests
            .Where(request => !open.Contains(request) && request.Formats.Any(format => withdrawing.Contains(format.Id)))
            .ToArray();

        var formatIds = open
            .Concat(withdrawn)
            .SelectMany(request => request.Formats)
            .Select(format => format.Id)
            .ToArray();
        if (formatIds.Length == 0)
        {
            return requests;
        }

        var jobs = await LoadJobsAsync(formatIds, cancellationToken);
        var artifacts = await LoadArtifactFormatsAsync(formatIds, cancellationToken);
        var sources = await LoadSourcesAsync(cancellationToken);
        var declined = await LoadDeclinedAsync(formatIds, cancellationToken);
        var review = await LoadReviewCandidatesAsync(open, sources, declined, cancellationToken);
        var supervised = await LoadSupervisedAsync(open, sources, declined, cancellationToken);

        var byRequest = new Dictionary<Guid, IReadOnlyDictionary<Guid, FormatAttentionView>>();
        foreach (var request in open.Concat(withdrawn))
        {
            var inputs = request.Formats
                .Select(format =>
                {
                    jobs.TryGetValue(format.Id, out var job);
                    review.TryGetValue(format.Id, out var reviewed);
                    supervised.TryGetValue(format.Id, out var searched);
                    return (format.Progress, new FormatLifecycleFacts(
                        format.Id,
                        request.Status,
                        format.Status,
                        QuestionOpen: request.NeedsReview?.QuestionFormatId == format.Id,
                        HasArtifact: artifacts.Contains(format.Id),
                        JobState: job?.State,
                        JobPhase: job?.Phase,
                        JobInteractionType: job?.InteractionType,
                        JobInteractionMessage: job?.InteractionMessage,
                        JobHold: job?.Hold ?? ProviderJobFormatHold.None,
                        ActionableReviewCandidates: reviewed?.Actionable ?? 0,
                        ReviewSources: reviewed?.Sources,
                        ActionableSupervisedCandidates: searched?.Actionable ?? 0,
                        BlockedSupervisedCandidates: searched?.Blocked ?? 0,
                        SupervisedSources: searched?.Sources,
                        BlockedReasons: searched?.BlockedReasons,
                        WithdrawalPending: job?.WithdrawalPending ?? false,
                        WithdrawalUnconfirmed: job?.WithdrawalUnconfirmed ?? false,
                        WithdrawalAttempts: job?.WithdrawalAttempts ?? 0,
                        WithdrawalEvidence: job?.WithdrawalEvidence,
                        JobApprovalHold: job?.ApprovalHold ?? ProviderJobApprovalHold.None));
                })
                .ToArray();
            byRequest[request.Id] = RequestFormatLifecycle.ProjectRequest(inputs);
        }

        return requests
            .Select(request => !byRequest.TryGetValue(request.Id, out var attention)
                ? request
                : request with
                {
                    Formats = request.Formats
                        .Select(format => attention.TryGetValue(format.Id, out var view)
                            ? administrator ? ForAdministrator(format, view) : ForRequester(format, view)
                            : format)
                        .ToArray()
                })
            .ToArray();
    }

    private static RequestFormatView ForAdministrator(RequestFormatView format, FormatAttentionView view) =>
        // A quiet pass-through keeps the progress the file or job already produced; anything this projection decided,
        // or any attention, replaces it with the administrator wording.
        view.Attention != RequestAttention.None || IsLifecycleCode(view.Code)
            ? format with { Progress = new RequestFormatProgressView(view.Code, view.Label ?? view.AdminText), Attention = view }
            : format with { Attention = view };

    private static RequestFormatView ForRequester(RequestFormatView format, FormatAttentionView view) =>
        format with { Progress = RequestFormatLifecycle.ForRequester(format.Progress, view) };

    private static bool IsLifecycleCode(string code) => code is
        RequestFormatLifecycle.AwaitingApproval or RequestFormatLifecycle.ApprovalPaused or
        RequestFormatLifecycle.PolicyBlocked or
        RequestFormatLifecycle.ApprovedWaiting or RequestFormatLifecycle.ApprovedHeld or
        RequestFormatLifecycle.PendingReconciliation or RequestFormatLifecycle.NotCollected or
        RequestFormatLifecycle.WithdrawalPending or RequestFormatLifecycle.AwaitingNextCheck;

    /// <summary>The newest live job of each format, or else its newest unfinished one (a failed job still tells a story).</summary>
    private async Task<Dictionary<Guid, JobFacts>> LoadJobsAsync(Guid[] formatIds, CancellationToken cancellationToken)
    {
        var rows = await database.ProviderAcquisitionJobs
            .AsNoTracking()
            .Where(job => formatIds.Contains(job.RequestFormatId) &&
                job.LifecycleState != ProviderAcquisitionJobLifecycleState.Completed &&
                job.LifecycleState != ProviderAcquisitionJobLifecycleState.Cancelled)
            .Select(job => new
            {
                job.RequestFormatId, job.LifecycleState, job.Phase, job.InteractionType, job.InteractionMessage,
                job.FormatHold, job.CreatedAtUtc, job.WithdrawalState, job.WithdrawalAttempts,
                job.ProviderJobId, job.WithdrawalReceiptRecovered, job.WithdrawalEvidence, job.WithdrawalReason,
                job.ApprovalHold
            })
            .ToArrayAsync(cancellationToken);
        return rows
            .GroupBy(row => row.RequestFormatId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var chosen = group
                        .OrderByDescending(row => row.LifecycleState is ProviderAcquisitionJobLifecycleState.Queued
                            or ProviderAcquisitionJobLifecycleState.Running or ProviderAcquisitionJobLifecycleState.Waiting)
                        .ThenByDescending(row => row.CreatedAtUtc)
                        .First();
                    var pending = group.Where(row => row.WithdrawalState == ProviderJobWithdrawalState.Pending).ToArray();
                    var held = pending
                        .Where(row => row.FormatHold != ProviderJobFormatHold.None ||
                            row.ProviderJobId == null || row.WithdrawalReceiptRecovered ||
                            row.WithdrawalReason == ProviderJobWithdrawalReason.AdministratorCancelled)
                        .ToArray();
                    return new JobFacts(
                        chosen.LifecycleState, chosen.Phase, chosen.InteractionType, chosen.InteractionMessage, chosen.FormatHold,
                        WithdrawalPending: pending.Length > 0,
                        WithdrawalUnconfirmed: held.Length > 0,
                        WithdrawalAttempts: pending.Length == 0 ? 0 : pending.Max(row => row.WithdrawalAttempts),
                        // The copy that holds the format explains the wait.
                        WithdrawalEvidence: (held.Length > 0 ? held : pending)
                            .OrderByDescending(row => row.CreatedAtUtc)
                            .FirstOrDefault()?.WithdrawalEvidence,
                        ApprovalHold: chosen.ApprovalHold);
                });
    }

    /// <summary>Formats that already hold a received copy someone could still use, as <c>HasAcquiredArtifactAsync</c> reads it.</summary>
    private async Task<HashSet<Guid>> LoadArtifactFormatsAsync(Guid[] formatIds, CancellationToken cancellationToken) =>
        (await database.MediaAssets
            .AsNoTracking()
            .Where(asset => formatIds.Contains(asset.AssociatedRequestFormatId) &&
                asset.StorageState != MediaAssetStorageState.Unmatched &&
                asset.StorageState != MediaAssetStorageState.Rejected &&
                asset.StorageState != MediaAssetStorageState.Destroyed)
            .Select(asset => asset.AssociatedRequestFormatId)
            .Distinct()
            .ToArrayAsync(cancellationToken)).ToHashSet();

    /// <summary>
    /// Which sources can still fetch a copy, by the rules acquisition itself applies: a registered built-in source that can
    /// download files and is switched on, else a registered external source that is enabled. An id that is neither (removed,
    /// never registered, or metadata-only) can fetch nothing, so it is never an assumption that it is "built in".
    /// </summary>
    private async Task<SourceDirectory> LoadSourcesAsync(CancellationToken cancellationToken)
    {
        var providers = await database.ExternalProviders.AsNoTracking().ToArrayAsync(cancellationToken);
        var settings = (await database.ProviderSettings.AsNoTracking().ToArrayAsync(cancellationToken))
            .ToDictionary(setting => setting.ProviderId, StringComparer.OrdinalIgnoreCase);
        var builtIn = providerRegistry.GetInstalledProviders()
            .Where(descriptor => descriptor.Capabilities.Contains(ProviderCapability.DirectAcquisition))
            .ToDictionary(
                descriptor => descriptor.Id,
                descriptor => new SourceFacts(
                    descriptor.DisplayName, ProviderState.IsUsable(descriptor, settings.GetValueOrDefault(descriptor.Id)), false),
                StringComparer.OrdinalIgnoreCase);
        var external = providers.ToDictionary(
            provider => provider.ProviderId,
            provider => new SourceFacts(provider.DisplayName, provider.IsEnabled, SupervisedSearchRules.IsSearchable(provider)),
            StringComparer.OrdinalIgnoreCase);
        return new SourceDirectory(builtIn, external);
    }

    private async Task<HashSet<(Guid FormatId, string ProviderId, string ResultId)>> LoadDeclinedAsync(
        Guid[] formatIds, CancellationToken cancellationToken)
    {
        var rows = await database.DeclinedRequestCandidates
            .AsNoTracking()
            .Where(declined => formatIds.Contains(declined.RequestFormatId))
            .Select(declined => new { declined.RequestFormatId, declined.ProviderId, declined.ProviderResultId })
            .ToArrayAsync(cancellationToken);
        return rows
            .Select(row => (row.RequestFormatId, row.ProviderId.ToLowerInvariant(), row.ProviderResultId))
            .ToHashSet();
    }

    /// <summary>
    /// Review copies a person could take: only while the request waits for review, only from a source that is still
    /// there to fetch them (a built-in source always is), and not already declined.
    /// </summary>
    private async Task<Dictionary<Guid, CandidateFacts>> LoadReviewCandidatesAsync(
        IReadOnlyList<BookRequestView> open, SourceDirectory sources,
        HashSet<(Guid FormatId, string ProviderId, string ResultId)> declined, CancellationToken cancellationToken)
    {
        var reviewIds = open.Where(request => request.Status == RequestStatus.NeedsReview).Select(request => request.Id).ToArray();
        if (reviewIds.Length == 0)
        {
            return [];
        }

        var rows = await database.RequestReviewCandidates
            .AsNoTracking()
            .Where(candidate => reviewIds.Contains(candidate.RequestId))
            .Select(candidate => new { candidate.RequestFormatId, candidate.ProviderId, candidate.ProviderResultId })
            .ToArrayAsync(cancellationToken);
        var result = new Dictionary<Guid, CandidateFacts>();
        foreach (var row in rows)
        {
            // Only a source that can still fetch the copy makes it something to approve. A source that was removed or
            // never existed leaves the stored copy as history; the request itself still needs the administrator.
            if (!sources.TryFindFetchable(row.ProviderId, out var source) ||
                declined.Contains((row.RequestFormatId, row.ProviderId.ToLowerInvariant(), row.ProviderResultId)))
            {
                continue;
            }

            var facts = result.TryGetValue(row.RequestFormatId, out var existing) ? existing : new CandidateFacts();
            facts.Actionable++;
            facts.Sources.Add(source.DisplayName);
            result[row.RequestFormatId] = facts;
        }

        return result;
    }

    /// <summary>
    /// What this request cycle's completed supervised searches offered: copies still requestable, and copies a source's
    /// policy blocks. An answer from an earlier cycle is history, not an offer.
    /// </summary>
    private async Task<Dictionary<Guid, CandidateFacts>> LoadSupervisedAsync(
        IReadOnlyList<BookRequestView> open, SourceDirectory sources,
        HashSet<(Guid FormatId, string ProviderId, string ResultId)> declined, CancellationToken cancellationToken)
    {
        var requestIds = open.Select(request => request.Id).ToArray();
        var searches = await database.SupervisedSearches
            .AsNoTracking()
            .Where(search => requestIds.Contains(search.RequestId) && search.CompletedAtUtc != null && search.CandidateCount > 0)
            .Select(search => new
            {
                search.RequestId, search.RequestFormatId, search.ProviderId, search.CycleStartedAtUtc, search.CandidatesJson
            })
            .ToArrayAsync(cancellationToken);
        if (searches.Length == 0)
        {
            return [];
        }

        var searchedRequestIds = searches.Select(search => search.RequestId).Distinct().ToArray();
        var history = (await database.RequestStatusHistory
                .AsNoTracking()
                .Where(entry => searchedRequestIds.Contains(entry.RequestId) && entry.ToStatus == RequestStatus.PendingAcquisition)
                .Select(entry => new { entry.RequestId, entry.FromStatus, entry.ToStatus, entry.OccurredAtUtc })
                .ToArrayAsync(cancellationToken))
            .GroupBy(entry => entry.RequestId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(entry => (entry.FromStatus, entry.ToStatus, entry.OccurredAtUtc)).ToArray());
        var cycles = open.Where(request => searchedRequestIds.Contains(request.Id)).ToDictionary(
            request => request.Id,
            request => SupervisedSearchRules.CycleStartedAtUtc(
                request.RequestedAtUtc, history.GetValueOrDefault(request.Id) ?? []));

        var result = new Dictionary<Guid, CandidateFacts>();
        foreach (var search in searches.Where(search => search.CycleStartedAtUtc == cycles[search.RequestId]))
        {
            var known = sources.External.TryGetValue(search.ProviderId, out var source);
            var candidates = JsonSerializer.Deserialize<SupervisedCandidate[]>(search.CandidatesJson, CandidateJson) ?? [];
            var facts = result.TryGetValue(search.RequestFormatId, out var existing) ? existing : new CandidateFacts();
            foreach (var candidate in candidates)
            {
                if (string.Equals(candidate.Availability, "Blocked", StringComparison.OrdinalIgnoreCase))
                {
                    facts.Blocked++;
                    if (!string.IsNullOrWhiteSpace(candidate.Reason))
                    {
                        facts.BlockedReasons.Add(candidate.Reason);
                    }
                }
                else if (known && source!.Searchable &&
                    !declined.Contains((search.RequestFormatId, search.ProviderId.ToLowerInvariant(), candidate.ProviderResultId)))
                {
                    facts.Actionable++;
                    facts.Sources.Add(source.DisplayName);
                }
            }

            result[search.RequestFormatId] = facts;
        }

        return result;
    }

    private sealed record JobFacts(
        ProviderAcquisitionJobLifecycleState State, string? Phase, string? InteractionType, string? InteractionMessage,
        ProviderJobFormatHold Hold, bool WithdrawalPending = false, bool WithdrawalUnconfirmed = false,
        int WithdrawalAttempts = 0, string? WithdrawalEvidence = null,
        ProviderJobApprovalHold ApprovalHold = ProviderJobApprovalHold.None);

    private sealed record SourceFacts(string DisplayName, bool Enabled, bool Searchable);

    /// <summary>The built-in sources that download files and the registered external sources, each looked up by id.</summary>
    private sealed record SourceDirectory(
        IReadOnlyDictionary<string, SourceFacts> BuiltIn, IReadOnlyDictionary<string, SourceFacts> External)
    {
        /// <summary>A built-in source is consulted first, as acquisition does; either way it must be switched on.</summary>
        public bool TryFindFetchable(string providerId, out SourceFacts source)
        {
            if (BuiltIn.TryGetValue(providerId, out var builtIn))
            {
                source = builtIn;
                return builtIn.Enabled;
            }

            if (External.TryGetValue(providerId, out var external))
            {
                source = external;
                return external.Enabled;
            }

            source = null!;
            return false;
        }
    }

    private sealed class CandidateFacts
    {
        public int Actionable { get; set; }

        public int Blocked { get; set; }

        public SortedSet<string> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);

        public SortedSet<string> BlockedReasons { get; } = new(StringComparer.Ordinal);
    }
}
