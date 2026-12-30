using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Persistence;

public sealed class RequestRepository(
    AppDbContext database,
    ICwaSettingsStore cwaSettingsStore,
    IAudiobookshelfSettingsStore audiobookshelfSettingsStore,
    IProviderRegistry providerRegistry,
    AcquisitionPreferenceService? preferences = null) : IRequestRepository, IBookRequestFulfillmentStore
{
    public Task<bool> WorkExistsAsync(Guid workId, CancellationToken cancellationToken) =>
        database.Works.AnyAsync(work => work.Id == workId && !work.IsRetired, cancellationToken);

    public async Task<IReadOnlyList<BookRequest>> GetActiveRequestsForWorkAsync(
        Guid userId,
        Guid workId,
        CancellationToken cancellationToken) =>
        await database.BookRequests
            .Include(request => request.Participants)
            .Include(request => request.Formats)
            .Include(request => request.ReviewCandidates)
            .Where(request => request.WorkId == workId &&
                (request.Status == RequestStatus.PendingAcquisition ||
                    request.Status == RequestStatus.NeedsReview))
            .OrderByDescending(request => request.RequestedAtUtc)
            .ToArrayAsync(cancellationToken);

    public Task<BookRequest?> FindOwnedRequestAsync(
        Guid requestId,
        Guid userId,
        CancellationToken cancellationToken) =>
        database.BookRequests
            .Include(request => request.Participants)
            .Include(request => request.Formats)
            .Include(request => request.StatusHistory)
            .Include(request => request.ReviewCandidates)
            .Include(request => request.DeclinedCandidates)
            .SingleOrDefaultAsync(
                // Deliberately includes a withdrawn participant: BookRequestService.TransitionAsync
                // reuses this same lookup to let someone who cancelled their
                // own request reopen it (RequestWorkflowEndpointTests.ARequesterCanWithdrawAndSafelyReopenTheirRequest).
                // Callers that must not act on a stale review for a withdrawn
                // participant check active participation themselves after
                // loading -- see AutomaticRequestFulfillmentService's
                // resolve/dismiss methods.
                request => request.Id == requestId && request.Participants.Any(participant => participant.UserId == userId),
                cancellationToken);

    public async Task<IReadOnlyList<BookRequestView>> ListForUserAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var requests = await ProjectViews(database.BookRequests.Where(request => request.Participants.Any(participant => participant.UserId == userId)), userId)
            .ToArrayAsync(cancellationToken);
        return await AddRequesterProgressAsync(requests, userId, cancellationToken);
    }

    public async Task<BookRequestView?> FindViewAsync(
        Guid requestId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var request = await ProjectViews(database.BookRequests
                .Where(request => request.Id == requestId && request.Participants.Any(participant => participant.UserId == userId)), userId)
            .SingleOrDefaultAsync(cancellationToken);
        if (request is null)
        {
            return null;
        }

        return (await AddRequesterProgressAsync([request], userId, cancellationToken)).Single();
    }

    public async Task<IReadOnlyList<AdminBookRequestView>> ListForAdminAsync(
        RequestStatus? status,
        CancellationToken cancellationToken)
    {
        var requests = database.BookRequests.AsQueryable();
        if (status is not null)
        {
            requests = requests.Where(request => request.Status == status);
        }

        var views = await ProjectAdminViews(requests).ToArrayAsync(cancellationToken);
        return await AddAdminProgressAsync(views, cancellationToken);
    }

    public Task<int> CountForAdminAsync(
        RequestStatus status,
        CancellationToken cancellationToken) =>
        database.BookRequests.CountAsync(request => request.Status == status, cancellationToken);

    public Task<BookRequest?> FindRequestForAdminAsync(
        Guid requestId,
        CancellationToken cancellationToken) =>
        database.BookRequests
            .Include(request => request.Participants)
            .Include(request => request.Formats)
            .Include(request => request.StatusHistory)
            .Include(request => request.ReviewCandidates)
            .Include(request => request.DeclinedCandidates)
            .SingleOrDefaultAsync(request => request.Id == requestId, cancellationToken);

    public async Task<IReadOnlyList<BookRequest>> ListPendingForAutomaticFulfillmentAsync(
        int maximumCount,
        CancellationToken cancellationToken,
        bool includeNeedsReview = false,
        bool includeProviderDisagreementReviews = false,
        bool includeSpentBudgetReviews = false,
        bool orderByLeastRecentlyAttempted = false,
        IReadOnlyCollection<Guid>? excludedFormatIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCount);

        var query = database.BookRequests
            .Include(request => request.Participants)
            .Include(request => request.Formats)
            .Include(request => request.StatusHistory)
            .Include(request => request.ReviewCandidates)
            .Include(request => request.DeclinedCandidates)
            .Where(request => !request.RequiresManualFulfillment &&
                (request.Status == RequestStatus.PendingAcquisition ||
                 (includeNeedsReview && request.Status == RequestStatus.NeedsReview &&
                  request.ReviewCategory == RequestReviewCategory.PreferenceAmbiguity) ||
                 // Sources that confidently disagree: nothing is stored to choose between, and nothing here resolves it.
                 (includeProviderDisagreementReviews && request.Status == RequestStatus.NeedsReview &&
                  request.ReviewCategory == RequestReviewCategory.ProviderDisagreement) ||
                 // A review opened after the attempt budget was spent (the recheck leaves its category unset). The caller
                 // decides per format whether the budget really is spent.
                 (includeSpentBudgetReviews && request.Status == RequestStatus.NeedsReview &&
                  (request.ReviewCategory == null || request.ReviewCategory == RequestReviewCategory.SecurityOrIdentityFailure))));
        if (excludedFormatIds is { Count: > 0 })
        {
            var excluded = excludedFormatIds.ToArray();
            query = query.Where(request => request.Formats.Any(format =>
                format.Status == RequestFormatStatus.Requested && !excluded.Contains(format.Id)));
        }

        // Oldest request first starves everything past the first batch once enough older requests are not yet due. Least
        // recently looked-at first (never looked-at first of all) lets every request come round.
        var ordered = orderByLeastRecentlyAttempted
            ? query
                .OrderBy(request => database.ProviderAttempts.Any(attempt => attempt.RequestId == request.Id) ? 1 : 0)
                .ThenBy(request => database.ProviderAttempts
                    .Where(attempt => attempt.RequestId == request.Id)
                    .Max(attempt => (DateTimeOffset?)attempt.AttemptedAtUtc))
                .ThenBy(request => request.RequestedAtUtc)
            : query.OrderBy(request => request.RequestedAtUtc);
        return await ordered
            .Take(maximumCount)
            .ToArrayAsync(cancellationToken);
    }

    public Task<bool> HasAcquiredArtifactAsync(
        Guid requestFormatId,
        CancellationToken cancellationToken) =>
        database.MediaAssets.AnyAsync(
            asset => asset.AssociatedRequestFormatId == requestFormatId &&
                asset.StorageState != MediaAssetStorageState.Unmatched &&
                asset.StorageState != MediaAssetStorageState.Rejected &&
                asset.StorageState != MediaAssetStorageState.Destroyed,
            cancellationToken);

    public Task<bool> HasDownloadInProgressAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
        database.ProviderAcquisitionJobs.AnyAsync(
            job => job.RequestFormatId == requestFormatId &&
                (job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                 job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running),
            cancellationToken);

    public Task<BookRequest?> FindByFormatIdAsync(
        Guid requestFormatId,
        CancellationToken cancellationToken) =>
        database.BookRequests
            .Include(request => request.Participants)
            .Include(request => request.Formats)
            .Include(request => request.StatusHistory)
            .Include(request => request.ReviewCandidates)
            .SingleOrDefaultAsync(
                request => request.Formats.Any(format => format.Id == requestFormatId),
                cancellationToken);

    public async Task<AdminBookRequestView?> FindAdminViewAsync(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var request = await ProjectAdminViews(database.BookRequests.Where(request => request.Id == requestId))
            .SingleOrDefaultAsync(cancellationToken);
        if (request is null)
        {
            return null;
        }

        return (await AddAdminProgressAsync([request], cancellationToken)).Single();
    }

    public async Task<IReadOnlyList<BookRequest>> ListForManualRecheckAsync(
        RequestStatus status,
        string? providerId,
        CancellationToken cancellationToken)
    {
        var query = database.BookRequests
            .Include(request => request.Participants)
            .Include(request => request.Formats)
            .Include(request => request.StatusHistory)
            .Include(request => request.ReviewCandidates)
            .Where(request => request.Status == status);

        if (providerId is not null)
        {
            query = query.Where(request =>
                database.ProviderAttempts.Any(attempt =>
                    attempt.RequestId == request.Id && attempt.ProviderId == providerId));
        }

        return await query
            .OrderBy(request => request.RequestedAtUtc)
            .ToArrayAsync(cancellationToken);
    }

    public void AddRequest(BookRequest request) => database.BookRequests.Add(request);

    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        database.SaveChangesAsync(cancellationToken);

    public async Task<TResult> InCreateRequestScopeAsync<TResult>(
        Guid userId,
        Guid workId,
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);

        // A caller may already have a transaction open (the web host does not, but
        // a test or a future composite command might); nesting one here would
        // throw, so join the existing scope instead.
        if (database.Database.CurrentTransaction is not null)
        {
            await AcquireLockAsync(workId, cancellationToken);
            return await operation(cancellationToken);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await AcquireLockAsync(workId, cancellationToken);
        var result = await operation(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Takes a transaction-scoped advisory lock keyed on Work across all requesters.
    /// </summary>
    /// <remarks>
    /// <c>pg_advisory_xact_lock</c> releases on commit or rollback, so a failed
    /// create cannot strand the lock. The keys are a namespace and a Work hash:
    /// a collision only makes two unrelated works serialize with each
    /// other, which costs a little concurrency and breaks nothing.
    /// </remarks>
    private async Task AcquireLockAsync(Guid workId, CancellationToken cancellationToken) =>
        _ = await database.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({831704}, {workId.GetHashCode()})",
            cancellationToken);

    /// <summary>
    /// Adds the state a requester can safely see for each format without loading
    /// asset metadata, scanner results, or destination failure details.
    /// </summary>
    private Task<IReadOnlyList<BookRequestView>> AddRequesterProgressAsync(
        IReadOnlyList<BookRequestView> requests,
        CancellationToken cancellationToken) => AddRequesterProgressAsync(requests, null, cancellationToken, administrator: true);

    /// <param name="administrator">
    /// Whether the views are the administrator's. The same lifecycle is projected either way; an administrator's format
    /// keeps its attention and administrator wording, a requester's gets generic wording and no attention.
    /// </param>
    private async Task<IReadOnlyList<BookRequestView>> AddRequesterProgressAsync(
        IReadOnlyList<BookRequestView> requests, Guid? viewerId, CancellationToken cancellationToken,
        bool administrator = false) =>
        await new RequestFormatLifecycleLoader(database, providerRegistry).ApplyAsync(
            await ApplyAwaitingSourceAsync(
                await AddWorkflowProgressAsync(requests, viewerId, cancellationToken), cancellationToken),
            administrator, cancellationToken);

    /// <summary>A format no source has yet: say so, rather than leaving it looking untouched or still on its last copy.</summary>
    private async Task<IReadOnlyList<BookRequestView>> ApplyAwaitingSourceAsync(
        IReadOnlyList<BookRequestView> requests, CancellationToken cancellationToken)
    {
        var formatIds = requests.SelectMany(request => request.Formats).Select(format => format.Id).ToArray();
        if (formatIds.Length == 0)
        {
            return requests;
        }

        var awaiting = (await database.RequestFormats.AsNoTracking()
            .Where(format => formatIds.Contains(format.Id) && format.AwaitingSourceSinceUtc != null &&
                format.Status == RequestFormatStatus.Requested)
            .Select(format => format.Id)
            .ToArrayAsync(cancellationToken)).ToHashSet();
        return awaiting.Count == 0
            ? requests
            : requests.Select(request => request with
            {
                Formats = request.Formats.Select(format => awaiting.Contains(format.Id)
                    ? format with { Progress = RequestFormatProgress.AwaitingSource }
                    : format).ToArray()
            }).ToArray();
    }

    private async Task<IReadOnlyList<BookRequestView>> AddWorkflowProgressAsync(
        IReadOnlyList<BookRequestView> requests, Guid? viewerId, CancellationToken cancellationToken)
    {
        // Independent of the format-progress lookups below (a Kindle delivery
        // attempt can exist -- and this needs to keep showing it -- even once
        // its request has no outstanding formats left).
        var kindleDeliveries = await LoadKindleDeliveriesAsync(requests, viewerId, cancellationToken);
        var needsReview = await LoadNeedsReviewAsync(requests, viewerId, cancellationToken);
        requests = ApplyNeedsReview(requests, needsReview);

        var formatIds = requests
            .SelectMany(request => request.Formats)
            .Select(format => format.Id)
            .ToArray();
        if (formatIds.Length == 0)
        {
            return ApplyKindleDeliveries(requests, kindleDeliveries);
        }

        // No MediaAsset exists yet for a format still tracked by a durable
        // provider job (protocol v2 §8) -- it hasn't completed, so none of
        // the asset/security/publishing lookups below apply to it. Loaded
        // independently of assetIds precisely because it must still surface
        // for a format that has never had one.
        // Failed is deliberately included here (unlike Completed/Cancelled): a
        // failed job is exactly the case where no MediaAsset exists to take
        // over the format's progress display, so excluding it left the
        // format silently reverting to a bare "Requested" state -- looking
        // identical to a format nothing had ever attempted.
        var providerJobs = await database.ProviderAcquisitionJobs
            .AsNoTracking()
            .Where(job =>
                formatIds.Contains(job.RequestFormatId) &&
                job.LifecycleState != ProviderAcquisitionJobLifecycleState.Completed &&
                job.LifecycleState != ProviderAcquisitionJobLifecycleState.Cancelled)
            .Select(job => new ProviderJobProgressRow(
                job.RequestFormatId, job.LifecycleState, job.Phase, job.CreatedAtUtc, job.IsAutomaticAcquisition))
            .ToArrayAsync(cancellationToken);
        var latestProviderJobs = providerJobs
            .GroupBy(job => job.RequestFormatId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(job => job.CreatedAtUtc).First());

        // These are separate, bounded projections rather than a large join of
        // collections. That avoids duplicating request rows and keeps each query
        // to the facts used in the requester-facing progress message.
        var assets = await database.MediaAssets
            .AsNoTracking()
            .Where(asset => formatIds.Contains(asset.AssociatedRequestFormatId))
            .Select(asset => new MediaAssetProgressRow(
                asset.Id,
                asset.AssociatedRequestFormatId,
                asset.StorageState,
                asset.CreatedAtUtc,
                asset.BundleId,
                asset.RuledOutAtUtc != null))
            .ToArrayAsync(cancellationToken);

        var latestAssets = assets
            .GroupBy(asset => asset.RequestFormatId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(asset => asset.CreatedAtUtc).First());
        var assetIds = latestAssets.Values.Select(asset => asset.AssetId).ToArray();
        if (assetIds.Length == 0)
        {
            return ApplyKindleDeliveries(ApplyNeedsReview(ApplyProviderJobProgress(requests, latestProviderJobs), needsReview), kindleDeliveries);
        }

        var evaluations = await database.SecurityEvaluations
            .AsNoTracking()
            .Where(evaluation => assetIds.Contains(evaluation.AssetId))
            .OrderByDescending(evaluation => evaluation.CreatedAtUtc)
            .Select(evaluation => new SecurityEvaluationProgressRow(
                evaluation.AssetId,
                evaluation.Status))
            .ToArrayAsync(cancellationToken);
        var latestEvaluations = evaluations
            .GroupBy(evaluation => evaluation.AssetId)
            .ToDictionary(group => group.Key, group => group.First().Status);

        var imports = await database.LibraryImports
            .AsNoTracking()
            .Where(import => assetIds.Contains(import.AssetId))
            .OrderByDescending(import => import.CreatedAtUtc)
            .Select(import => new LibraryImportProgressRow(import.AssetId, import.Status, import.ExternalBookId))
            .ToArrayAsync(cancellationToken);
        var latestImports = imports
            .GroupBy(import => import.AssetId)
            .ToDictionary(group => group.Key, group => group.First());

        // A bundle's Delivery (e.g. a chaptered audiobook) is keyed by
        // BundleId rather than any single track's AssetId, so its lookup
        // needs both.
        var bundleIds = latestAssets.Values
            .Where(asset => asset.BundleId.HasValue)
            .Select(asset => asset.BundleId!.Value)
            .Distinct()
            .ToArray();

        var deliveries = await database.Deliveries
            .AsNoTracking()
            .Where(delivery =>
                (delivery.AssetId != null && assetIds.Contains(delivery.AssetId.Value)) ||
                (delivery.BundleId != null && bundleIds.Contains(delivery.BundleId.Value)))
            .OrderByDescending(delivery => delivery.CreatedAtUtc)
            .Select(delivery => new DeliveryProgressRow(
                delivery.AssetId, delivery.BundleId, delivery.Status, delivery.ExternalItemId))
            .ToArrayAsync(cancellationToken);
        var latestDeliveriesByAsset = deliveries
            .Where(delivery => delivery.AssetId.HasValue)
            .GroupBy(delivery => delivery.AssetId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
        var latestDeliveriesByBundle = deliveries
            .Where(delivery => delivery.BundleId.HasValue)
            .GroupBy(delivery => delivery.BundleId!.Value)
            .ToDictionary(group => group.Key, group => group.First());

        // Deep links are only ever built once, off the settings row (not per
        // format) -- and only queried at all when something in this batch
        // actually reached the terminal state that carries a usable external
        // id (an empty/all-pending batch never touches these stores).
        var cwaSettings = latestImports.Values.Any(import =>
                import.Status == LibraryImportStatus.Available && import.ExternalBookId is not null)
            ? await cwaSettingsStore.FindAsync(cancellationToken)
            : null;
        var audiobookshelfSettings = latestDeliveriesByAsset.Values.Concat(latestDeliveriesByBundle.Values).Any(
                delivery => delivery.Status == AudiobookshelfDeliveryStatus.Delivered && delivery.ExternalItemId is not null)
            ? await audiobookshelfSettingsStore.FindAsync(cancellationToken)
            : null;

        var enriched = requests
            .Select(request => request with
            {
                Formats = request.Formats
                    .Select(format =>
                    {
                        if (!latestAssets.TryGetValue(format.Id, out var asset))
                        {
                            return latestProviderJobs.TryGetValue(format.Id, out var providerJob)
                                ? WithProviderJobProgress(format, providerJob, request.Status)
                                : format;
                        }

                        SecurityEvaluationStatus? securityStatus =
                            latestEvaluations.TryGetValue(asset.AssetId, out var evaluation)
                                ? evaluation
                                : null;
                        LibraryImportProgressRow? libraryImport =
                            latestImports.TryGetValue(asset.AssetId, out var libraryImportRow)
                                ? libraryImportRow
                                : null;
                        DeliveryProgressRow? delivery = asset.BundleId.HasValue
                            ? (latestDeliveriesByBundle.TryGetValue(asset.BundleId.Value, out var bundleDelivery)
                                ? bundleDelivery
                                : null)
                            : (latestDeliveriesByAsset.TryGetValue(asset.AssetId, out var assetDelivery)
                                ? assetDelivery
                                : null);

                        // Read the external id only once the underlying row
                        // has reached its terminal Available/Delivered state --
                        // a retry (see LibraryImport.ResetForRetry) resets
                        // Status but leaves a prior ExternalBookId in place,
                        // so this gate is what stops a mid-retry format from
                        // linking to a superseded import.
                        var externalActionUri = libraryImport is { Status: LibraryImportStatus.Available }
                            ? ExternalLibraryLinks.BuildCwaBookLink(cwaSettings, libraryImport.ExternalBookId)
                            : delivery is { Status: AudiobookshelfDeliveryStatus.Delivered }
                                ? ExternalLibraryLinks.BuildAudiobookshelfItemLink(
                                    audiobookshelfSettings, delivery.ExternalItemId)
                                : null;

                        return format with
                        {
                            Progress = RequestFormatProgress.Describe(
                                asset.StorageState,
                                securityStatus,
                                libraryImport?.Status,
                                delivery?.Status,
                                assetRuledOut: asset.RuledOut,
                                requestInReview: request.Status == RequestStatus.NeedsReview),
                            ExternalActionUri = externalActionUri
                        };
                    })
                    .ToArray()
            })
            .ToArray();

        return ApplyKindleDeliveries(ApplyNeedsReview(enriched, needsReview), kindleDeliveries);
    }

    /// <summary>
    /// The viewer's own most recent attempt for each Kindle a request was sent
    /// to, keyed by <c>RequestId</c>. Filtered by the viewer, so another
    /// participant's delivery status on a shared request never shows.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<RequestKindleDeliveryView>>> LoadKindleDeliveriesAsync(
        IReadOnlyList<BookRequestView> requests, Guid? viewerId, CancellationToken cancellationToken)
    {
        if (viewerId is not { } userId || requests.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<RequestKindleDeliveryView>>();
        }

        var requestIds = requests.Select(request => request.Id).ToArray();
        var attempts = await (
                from attempt in database.DeliveryAttempts.AsNoTracking()
                join target in database.DeliveryTargets.AsNoTracking() on attempt.DeliveryTargetId equals target.Id
                where attempt.UserId == userId && attempt.RequestId != null && requestIds.Contains(attempt.RequestId!.Value)
                select new KindleDeliveryProgressRow(
                    attempt.RequestId!.Value, attempt.DeliveryTargetId, attempt.Id, attempt.Status,
                    attempt.FailureReason, attempt.AttemptNumber, attempt.ConfirmationStatus,
                    target.Name, target.DeletedAtUtc != null, target.CreatedAtUtc))
            .ToArrayAsync(cancellationToken);

        return attempts
            .GroupBy(attempt => attempt.RequestId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<RequestKindleDeliveryView>)group
                    .GroupBy(attempt => attempt.DeliveryTargetId)
                    .Select(kindle => kindle.MaxBy(attempt => attempt.AttemptNumber)!)
                    .OrderBy(attempt => attempt.KindleAddedAtUtc).ThenBy(attempt => attempt.DeliveryTargetId)
                    .Select(attempt => new RequestKindleDeliveryView(
                        attempt.AttemptId, attempt.Status, attempt.FailureReason,
                        attempt.AttemptNumber, attempt.ConfirmationStatus, attempt.KindleName, attempt.KindleDeleted))
                    .ToArray());
    }

    /// <summary>
    /// Every format that has no <see cref="MediaAssetProgressRow"/> at all
    /// still needs a chance to show a durable provider job's progress --
    /// this is the path taken when nothing in the whole batch has ever
    /// produced an asset.
    /// </summary>
    private static IReadOnlyList<BookRequestView> ApplyProviderJobProgress(
        IReadOnlyList<BookRequestView> requests,
        IReadOnlyDictionary<Guid, ProviderJobProgressRow> latestProviderJobs) =>
        latestProviderJobs.Count == 0
            ? requests
            : requests
                .Select(request => request with
                {
                    Formats = request.Formats
                        .Select(format => latestProviderJobs.TryGetValue(format.Id, out var providerJob)
                            ? WithProviderJobProgress(format, providerJob, request.Status)
                            : format)
                        .ToArray()
                })
                .ToArray();

    private static RequestFormatView WithProviderJobProgress(
        RequestFormatView format, ProviderJobProgressRow providerJob, RequestStatus requestStatus) =>
        format with
        {
            Progress = RequestFormatProgress.Describe(
                assetState: null,
                securityStatus: null,
                libraryImportStatus: null,
                deliveryStatus: null,
                providerJobState: providerJob.LifecycleState,
                providerJobPhase: providerJob.Phase,
                // The retry loop only leaves a request pending after an
                // automatic job fails when it is about to try another copy;
                // an exhausted budget moves it to review. A failed job on a
                // request that is not pending, or one a librarian started by
                // hand, genuinely needs attention and keeps the red chip.
                providerJobAdvancingToNextCandidate:
                    providerJob.IsAutomaticAcquisition && requestStatus == RequestStatus.PendingAcquisition,
                requestInReview: requestStatus == RequestStatus.NeedsReview),
            // Provider interaction control is an administrator-only,
            // server-brokered workflow. Never turn a provider URL into a
            // requester-visible link while its job is active.
            ExternalActionUri = null
        };

    private static IReadOnlyList<BookRequestView> ApplyKindleDeliveries(
        IReadOnlyList<BookRequestView> requests,
        IReadOnlyDictionary<Guid, IReadOnlyList<RequestKindleDeliveryView>> deliveries) =>
        deliveries.Count == 0
            ? requests
            : requests
                .Select(request => deliveries.TryGetValue(request.Id, out var kindles)
                    ? request with { KindleDeliveries = kindles }
                    : request)
                .ToArray();

    /// <summary>
    /// SELFSERV-1: only a <see cref="RequestReviewCategory.PreferenceAmbiguity"/>
    /// review is ever loaded here -- <see cref="RequestReviewCategory.ProviderDisagreement"/>/
    /// <see cref="RequestReviewCategory.SecurityOrIdentityFailure"/> stay
    /// admin-only and unchanged, with nothing new for the owner to see.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, RequestNeedsReviewView>> LoadNeedsReviewAsync(
        IReadOnlyList<BookRequestView> requests, Guid? viewerId, CancellationToken cancellationToken)
    {
        var needsReviewIds = requests
            .Where(request => request.Status == RequestStatus.NeedsReview)
            .Select(request => request.Id)
            .ToArray();
        if (needsReviewIds.Length == 0)
        {
            return new Dictionary<Guid, RequestNeedsReviewView>();
        }

        var preferenceReviews = await database.BookRequests
            .AsNoTracking()
            .Where(request => needsReviewIds.Contains(request.Id) &&
                request.ReviewCategory == RequestReviewCategory.PreferenceAmbiguity)
            .Select(request => new PreferenceReviewRow(
                request.Id,
                request.StatusHistory
                    .Where(history => !history.IsNote)
                    .OrderByDescending(history => history.OccurredAtUtc)
                    .Select(history => history.Reason)
                    .FirstOrDefault(), request.QuestionKind, request.QuestionFormatId, request.QuestionAskedAtUtc))
            .ToArrayAsync(cancellationToken);
        var preferenceAmbiguityIds = preferenceReviews.Select(review => review.RequestId).ToArray();
        if (preferenceAmbiguityIds.Length == 0)
        {
            return new Dictionary<Guid, RequestNeedsReviewView>();
        }

        var candidates = await database.RequestReviewCandidates
            .AsNoTracking()
            .Where(candidate => preferenceAmbiguityIds.Contains(candidate.RequestId))
            .OrderBy(candidate => candidate.DisplayOrder)
            .Select(candidate => new RequestReviewCandidateRow(
                candidate.RequestId, candidate.Id, candidate.Title,
                candidate.TitleIsRequestFallback ? null : candidate.Author, candidate.Language, candidate.Details,
                candidate.TitleIsRequestFallback && candidate.ReleaseName != null, candidate.ProviderId))
            .ToArrayAsync(cancellationToken);
        var providerIds = candidates.Select(candidate => candidate.ProviderId).Distinct().ToArray();
        var addedSourceIds = (await database.ExternalProviders.AsNoTracking()
                .Where(provider => providerIds.Contains(provider.ProviderId))
                .Select(provider => provider.ProviderId)
                .ToArrayAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Unless it was put to the requester as a question, a copy from an added source (or one known only by a release
        // name) is a librarian's decision: the requester is shown no copies and cannot accept or dismiss them.
        var librarianReviewIds = candidates.Where(candidate =>
                (candidate.ReleaseOnlyIdentity || addedSourceIds.Contains(candidate.ProviderId)) &&
                preferenceReviews.Single(review => review.RequestId == candidate.RequestId).QuestionKind is null)
            .Select(candidate => candidate.RequestId).ToHashSet();
        var candidatesByRequest = candidates
            .GroupBy(candidate => candidate.RequestId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<RequestReviewCandidateView>)group
                    .Select(candidate => new RequestReviewCandidateView(
                        candidate.CandidateId, candidate.Title, candidate.Author, candidate.Language, candidate.Details))
                    .ToArray());

        var reviews = preferenceAmbiguityIds.ToDictionary(
            requestId => requestId,
            requestId => new RequestNeedsReviewView(
                RequestReviewCategory.PreferenceAmbiguity,
                !librarianReviewIds.Contains(requestId) && candidatesByRequest.TryGetValue(requestId, out var list) ? list : [],
                preferenceReviews.Single(review => review.RequestId == requestId).Reason,
                preferenceReviews.Single(review => review.RequestId == requestId).QuestionKind,
                preferenceReviews.Single(review => review.RequestId == requestId).QuestionFormatId,
                preferenceReviews.Single(review => review.RequestId == requestId).QuestionAskedAtUtc,
                CanAnswer: !librarianReviewIds.Contains(requestId)));
        if (viewerId is { } viewer && preferences is not null)
        {
            var participants = await database.BookRequests.AsNoTracking().Where(r => preferenceAmbiguityIds.Contains(r.Id))
                .Select(r => new { r.Id, Users = r.Participants.Where(p => p.WithdrawnAtUtc == null).Select(p => p.UserId).ToArray() })
                .ToDictionaryAsync(r => r.Id, r => r.Users, cancellationToken);
            foreach (var (id, review) in reviews.ToArray())
            {
                // The question may be answered between the two projection queries.
                if (review.QuestionKind is not { } kind || review.Candidates.Count != 1) continue;
                var language = review.Candidates.Single().Language;
                var missing = await preferences.MissingAsync(participants[id], kind, language, cancellationToken);
                reviews[id] = review with { CanAnswer = missing.Contains(viewer), WaitingForRequesterCount = missing.Count,
                    CanSavePreference = missing.Contains(viewer) && AcquisitionPreferenceService.Key(kind, language) is not null };
            }
        }
        return reviews;
    }

    private static IReadOnlyList<BookRequestView> ApplyNeedsReview(
        IReadOnlyList<BookRequestView> requests, IReadOnlyDictionary<Guid, RequestNeedsReviewView> reviews) =>
        reviews.Count == 0
            ? requests
            : requests
                .Select(request => reviews.TryGetValue(request.Id, out var review)
                    ? request with { NeedsReview = review,
                        Formats = request.Formats.Select(f => review.QuestionFormatId == f.Id
                            ? f with { Progress = RequestFormatProgress.QuestionOpen } : f).ToArray() }
                    : request)
                .ToArray();

    private async Task<IReadOnlyList<AdminBookRequestView>> AddAdminProgressAsync(
        IReadOnlyList<AdminBookRequestView> requests,
        CancellationToken cancellationToken)
    {
        var progress = await AddRequesterProgressAsync(
            requests.Select(request => request.Request).ToArray(),
            cancellationToken);
        var progressByRequestId = progress.ToDictionary(request => request.Id);
        var requestIds = requests.Select(request => request.Request.Id).ToArray();
        var providerJobs = await database.ProviderAcquisitionJobs.AsNoTracking()
            .Where(job => requestIds.Contains(job.RequestId) &&
                (job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running ||
                 job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued))
            .Select(job => new
            {
                job.RequestId, job.RequestFormatId, job.ProviderId, job.Phase,
                job.ProgressPercent, job.ProgressMessage
            }).ToArrayAsync(cancellationToken);

        return requests
            .Select(request => request with
            {
                Request = progressByRequestId[request.Request.Id],
                ProviderJobs = providerJobs.Where(job => job.RequestId == request.Request.Id)
                    .Select(job => new AdminProviderJobProgressView(job.RequestFormatId, job.ProviderId,
                        job.Phase, job.ProgressPercent, job.ProgressMessage)).ToArray()
            })
            .ToArray();
    }

    /// <summary>
    /// Projects requests with the Work facts My Requests displays.
    /// </summary>
    /// <remarks>
    /// The Work is joined by key rather than reached through a navigation:
    /// <see cref="BookRequest"/> deliberately holds no reference into the catalog
    /// graph, because a request means "this book", not "this row and everything
    /// hanging off it".
    /// <para>
    /// The ordering belongs inside the projection: applying it to the projected
    /// records afterwards is not translatable, and sorting most-recent-first in
    /// the database keeps My Requests from paging through everything later.
    /// </para>
    /// </remarks>
    private IQueryable<BookRequestView> ProjectViews(IQueryable<BookRequest> requests, Guid userId) =>
        from request in requests
        join work in database.Works on request.WorkId equals work.Id
        orderby request.StatusChangedAtUtc descending
        select new BookRequestView(
            request.Id,
            request.WorkId,
            work.CanonicalTitle,
            work.Authors
                .OrderBy(author => author.Ordinal)
                .Select(author => author.Author.CanonicalName)
                .ToList(),
            work.CoverUrl,
            request.Participants.Any(participant => participant.UserId == userId && participant.WithdrawnAtUtc != null)
                ? RequestStatus.Cancelled
                : request.Formats.Where(format => request.Participants.Any(participant => participant.UserId == userId &&
                    ((format.MediaType == RequestMediaType.Ebook && participant.WantsEbook) ||
                     (format.MediaType == RequestMediaType.Audiobook && participant.WantsAudiobook))))
                    .All(format => format.Status == RequestFormatStatus.Available) ? RequestStatus.Available : request.Status,
            request.Formats
                .Where(format => request.Participants.Any(participant => participant.UserId == userId &&
                    ((format.MediaType == RequestMediaType.Ebook && participant.WantsEbook) ||
                     (format.MediaType == RequestMediaType.Audiobook && participant.WantsAudiobook))))
                .OrderBy(format => format.MediaType)
                .Select(format => new RequestFormatView(format.Id, format.MediaType, format.Status))
                .ToList(),
            request.Participants.Where(participant => participant.UserId == userId).Select(participant => participant.Note).FirstOrDefault(),
            request.AdminNote,
            request.RequestedAtUtc,
            request.StatusChangedAtUtc,
            request.Version,
            request.Participants.Count(participant => participant.WithdrawnAtUtc == null),
            request.RequiresManualFulfillment,
            request.VersionKind,
            request.VersionDetails,
            request.Participants.Where(participant => participant.UserId == userId)
                .SelectMany(participant => participant.DeliveryTargets)
                .Where(link => database.DeliveryTargets.Any(target =>
                    target.Id == link.DeliveryTargetId && target.DeletedAtUtc == null))
                .Select(link => link.DeliveryTargetId)
                .ToList(),
            null,
            null,
            request.ReportResolvedAtUtc != null &&
                !request.Participants.Any(participant => participant.UserId == userId && participant.WithdrawnAtUtc != null));

    /// <summary>
    /// The queue projection explicitly joins the Identity user. This association
    /// is deliberately limited to the administrator-only query: a requester's
    /// identity never crosses into their family member's My Requests response.
    /// </summary>
    private IQueryable<AdminBookRequestView> ProjectAdminViews(IQueryable<BookRequest> requests) =>
        from request in requests
        join work in database.Works on request.WorkId equals work.Id
        join user in database.Users on request.UserId equals user.Id
        orderby request.StatusChangedAtUtc descending
        select new AdminBookRequestView(
            new BookRequestView(
                request.Id,
                request.WorkId,
                work.CanonicalTitle,
                work.Authors
                    .OrderBy(author => author.Ordinal)
                    .Select(author => author.Author.CanonicalName)
                    .ToList(),
                work.CoverUrl,
                request.Status,
                request.Formats
                    .OrderBy(format => format.MediaType)
                    .Select(format => new RequestFormatView(format.Id, format.MediaType, format.Status))
                    .ToList(),
                request.RequesterNote,
                request.AdminNote,
                request.RequestedAtUtc,
                request.StatusChangedAtUtc,
                request.Version,
                request.Participants.Count(participant => participant.WithdrawnAtUtc == null),
                request.RequiresManualFulfillment,
                request.VersionKind,
                request.VersionDetails,
                null,
                null,
                null,
                request.ReportResolvedAtUtc != null),
            user.DisplayName,
            user.Email!,
            request.StatusHistory
                .OrderBy(history => history.OccurredAtUtc)
                .Select(history => new RequestStatusHistoryView(
                    history.FromStatus,
                    history.ToStatus,
                    history.Reason,
                    history.OccurredAtUtc))
                .ToList(),
            request.Participants.Select(participant => new RequestParticipantView(
                database.Users.Where(member => member.Id == participant.UserId).Select(member => member.DisplayName).First(),
                database.Users.Where(member => member.Id == participant.UserId).Select(member => member.Email!).First(),
                participant.Note,
                participant.WithdrawnAtUtc != null)).ToList(),
            request.ReviewCandidates
                .OrderBy(candidate => candidate.DisplayOrder)
                .Select(candidate => new AdminRequestReviewCandidateView(
                    candidate.Id,
                    candidate.RequestFormatId,
                    candidate.ProviderId,
                    candidate.ProviderResultId,
                    candidate.Title,
                    candidate.Author,
                    candidate.Language,
                    candidate.Details,
                    candidate.AdminInspectionUri,
                    candidate.ReleaseName,
                    candidate.TitleIsRequestFallback,
                    candidate.AdminSourceSummary,
                    candidate.CreatedAtUtc))
                .ToList());

    private sealed record ProviderJobProgressRow(
        Guid RequestFormatId,
        ProviderAcquisitionJobLifecycleState LifecycleState,
        string? Phase,
        DateTimeOffset CreatedAtUtc,
        bool IsAutomaticAcquisition);

    private sealed record MediaAssetProgressRow(
        Guid AssetId,
        Guid RequestFormatId,
        MediaAssetStorageState StorageState,
        DateTimeOffset CreatedAtUtc,
        Guid? BundleId,
        bool RuledOut = false);

    private sealed record SecurityEvaluationProgressRow(
        Guid AssetId,
        SecurityEvaluationStatus Status);

    private sealed record LibraryImportProgressRow(Guid AssetId, LibraryImportStatus Status, string? ExternalBookId);

    private sealed record DeliveryProgressRow(
        Guid? AssetId, Guid? BundleId, AudiobookshelfDeliveryStatus Status, string? ExternalItemId);

    private sealed record KindleDeliveryProgressRow(
        Guid RequestId, Guid DeliveryTargetId, Guid AttemptId, DeliveryAttemptStatus Status,
        string? FailureReason, int AttemptNumber, DeliveryConfirmationStatus ConfirmationStatus,
        string KindleName, bool KindleDeleted, DateTimeOffset KindleAddedAtUtc);

    private sealed record RequestReviewCandidateRow(
        Guid RequestId, Guid CandidateId, string Title, string? Author, string? Language, string? Details, bool ReleaseOnlyIdentity, string ProviderId);

    private sealed record PreferenceReviewRow(Guid RequestId, string? Reason, AcquisitionQuestionKind? QuestionKind, Guid? QuestionFormatId, DateTimeOffset? QuestionAskedAtUtc);
}
