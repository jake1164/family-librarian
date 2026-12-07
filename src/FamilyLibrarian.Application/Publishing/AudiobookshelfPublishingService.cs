using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>
/// Delivers an approved audiobook <c>MediaAsset</c> to Audiobookshelf via its
/// upload API.
/// </summary>
/// <remarks>
/// Searches for an existing matching item before uploading, so a Recheck
/// after a failure that certainly sent nothing never creates a duplicate -- mirrors how
/// third-party Audiobookshelf integrations behave. Same synchronous/no-polling posture as
/// <see cref="CwaPublishingService"/>.
/// <para>
/// A failure is either certain (nothing was stored, so publishing again is safe: <c>Failed</c>) or uncertain (the files may
/// have arrived but the answer was lost: <c>NeedsReview</c>). An uncertain delivery is never uploaded again by itself; it is
/// reconciled against the library by the exact upload folder, and only an administrator's explicit confirmation can send it
/// again. Every retry reuses the already validated trusted file and never reacquires anything.
/// </para>
/// </remarks>
public sealed class AudiobookshelfPublishingService(
    IAudiobookshelfSettingsStore settingsStore,
    IAudiobookshelfDeliveryRepository repository,
    ISecurityEvaluationRepository assets,
    IAssetStagingStore stagingStore,
    IAudiobookshelfApiClient apiClient,
    IWorkLookup workLookup,
    IBookRequestFulfillmentStore requestFulfillment,
    IAuditWriter audit,
    IClock clock,
    NotificationService notifications,
    Acquisition.FulfilledFormatDownloadCancellation? remainingDownloads = null,
    IPublishLeaseProvider? leases = null)
{
    /// <summary>The lease used when none is registered: it covers this process only.</summary>
    private static readonly ProcessPublishLeaseProvider ProcessLeases = new();

    /// <summary>
    /// One publish, recheck or retry at a time per asset (or per bundle). The lease is held across the whole upload, so a second
    /// request for the same item waits and then decides from the state the first one left, instead of uploading alongside it.
    /// With the database-backed provider the lease also covers other processes, and it disappears by itself if its holder dies.
    /// </summary>
    private IPublishLeaseProvider Leases => leases ?? ProcessLeases;

    /// <summary>How a pass over a delivery may treat the destination.</summary>
    private enum PublishIntent
    {
        /// <summary>A first attempt, or a retry after a failure that certainly sent nothing: check for the item, then upload.</summary>
        Publish,

        /// <summary>An uncertain upload being checked: look for the item it created and never upload.</summary>
        Reconcile,

        /// <summary>An administrator confirmed a possible duplicate: look once more, then upload if the item is not there.</summary>
        ConfirmedRetry
    }

    public async Task PublishAsync(MediaAsset asset, CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null || !settings.IsEnabled)
        {
            return;
        }

        await using var lease = await Leases.AcquireAsync(asset.Id, cancellationToken);

        var delivery = await repository.FindByAssetIdAsync(asset.Id, cancellationToken);
        if (delivery is null)
        {
            delivery = new AudiobookshelfDelivery(asset.Id, clock.UtcNow);
            repository.Add(delivery);
        }
        else if (!await CanPublishExistingAsync(delivery, cancellationToken))
        {
            return;
        }

        await ExecutePublishAsync(asset, delivery, PublishIntent.Publish, cancellationToken);
    }

    /// <summary>
    /// Whether an existing delivery may be uploaded again by an ordinary publish. Only a failure that certainly sent nothing
    /// may; anything that was or may have been sent is left to Recheck, so approving or re-triggering a file can never create
    /// a second library item. Runs holding the delivery's lease, so an "uploading" row is a leftover (its holder is gone), never one in flight.
    /// </summary>
    private async Task<bool> CanPublishExistingAsync(AudiobookshelfDelivery delivery, CancellationToken cancellationToken)
    {
        switch (delivery.Status)
        {
            case AudiobookshelfDeliveryStatus.Failed:
                delivery.ResetForRetry();
                return true;
            case AudiobookshelfDeliveryStatus.Uploading:
                delivery.MarkNeedsReview(AudiobookshelfFailure.LostUpload().Message);
                await repository.SaveChangesAsync(cancellationToken);
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// Rechecks every Audiobookshelf delivery still awaiting confirmation: those waiting for the library to list the item and
    /// those held for review after an uncertain upload. Mirrors <see cref="CwaPublishingService.RecheckAwaitingVerificationAsync"/>
    /// -- this only performs API reads; it never uploads, so it can never create a duplicate.
    /// </summary>
    public async Task<int> RecheckAwaitingVerificationAsync(CancellationToken cancellationToken)
    {
        var deliveryIds = await repository.ListAwaitingVerificationIdsAsync(cancellationToken);
        foreach (var deliveryId in deliveryIds)
        {
            try
            {
                await RecheckAsync(deliveryId, cancellationToken);
            }
            catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
            {
                // One delivery that cannot be checked right now must not stop the others; it stays as it was for the next pass.
            }
        }

        return deliveryIds.Count;
    }

    /// <summary>
    /// The one action behind both buttons. A failed delivery is published again (<b>Retry publishing</b>); one waiting for the
    /// library, or held for review, is checked against it (<b>Recheck</b>). A held delivery is only ever uploaded again when
    /// <paramref name="confirmPossibleDuplicate"/> is true, the library has been searched for the item first, and the delivery
    /// was held when the request was made.
    /// </summary>
    /// <returns><c>false</c> when no matching delivery exists.</returns>
    public async Task<bool> RecheckAsync(
        Guid deliveryId, CancellationToken cancellationToken, bool confirmPossibleDuplicate = false)
    {
        var delivery = await repository.FindAsync(deliveryId, cancellationToken);
        if (delivery is null)
        {
            return false;
        }

        var statusAtRequest = delivery.Status;
        var key = delivery.BundleId ?? delivery.AssetId!.Value;

        // An "uploading" row is either an upload in flight right now (skip it, its own pass will record the outcome) or a
        // leftover of one that never recorded its answer. The lease is held for the whole of an upload, here or in any other
        // process sharing it, and released if its holder dies, so being able to take it without waiting proves the upload is
        // not running and tells the two apart without waiting on a ten-minute upload.
        await using var lease = statusAtRequest == AudiobookshelfDeliveryStatus.Uploading
            ? await Leases.TryAcquireAsync(key, cancellationToken)
            : await Leases.AcquireAsync(key, cancellationToken);
        if (lease is null)
        {
            return true;
        }

        // Another request may have finished while this one waited: decide from what it left, not from what was seen at the door.
        await repository.ReloadAsync(delivery, cancellationToken);
        var confirmed = confirmPossibleDuplicate
            && statusAtRequest == AudiobookshelfDeliveryStatus.NeedsReview
            && delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview;

        if (delivery.Status == AudiobookshelfDeliveryStatus.Uploading)
        {
            delivery.MarkNeedsReview(AudiobookshelfFailure.LostUpload().Message);
            await repository.SaveChangesAsync(cancellationToken);
        }

        if (delivery.Status == AudiobookshelfDeliveryStatus.Delivered)
        {
            return true;
        }

        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null || !settings.IsEnabled)
        {
            if (delivery.Status == AudiobookshelfDeliveryStatus.Failed)
            {
                delivery.MarkFailed("Audiobookshelf is no longer configured.", clock.UtcNow);
                await repository.SaveChangesAsync(cancellationToken);
            }

            return true;
        }

        if (delivery.BundleId is { } bundleId)
        {
            var tracks = await assets.FindAssetsByBundleIdAsync(bundleId, cancellationToken);
            if (tracks.Count == 0)
            {
                delivery.MarkFailed("The source files no longer exist.", clock.UtcNow);
                await repository.SaveChangesAsync(cancellationToken);
                return true;
            }

            switch (delivery.Status)
            {
                case AudiobookshelfDeliveryStatus.Failed:
                    delivery.ResetForRetry();
                    await ExecuteBundlePublishAsync(tracks, delivery, PublishIntent.Publish, cancellationToken);
                    break;
                case AudiobookshelfDeliveryStatus.NeedsReview:
                    await ExecuteBundlePublishAsync(
                        tracks, delivery, confirmed ? PublishIntent.ConfirmedRetry : PublishIntent.Reconcile, cancellationToken);
                    break;
                case AudiobookshelfDeliveryStatus.Verifying:
                    var bundleWork = await workLookup.FindAsync(tracks[0].WorkId, cancellationToken);
                    await TryVerifyAsync(
                        delivery, tracks,
                        bundleWork?.Title ?? "Unknown title", bundleWork?.PrimaryAuthor, cancellationToken);
                    break;
            }

            return true;
        }

        var asset = await assets.FindAssetAsync(delivery.AssetId!.Value, cancellationToken);
        if (asset is null)
        {
            delivery.MarkFailed("The source file no longer exists.", clock.UtcNow);
            await repository.SaveChangesAsync(cancellationToken);
            return true;
        }

        switch (delivery.Status)
        {
            case AudiobookshelfDeliveryStatus.Failed:
                delivery.ResetForRetry();
                await ExecutePublishAsync(asset, delivery, PublishIntent.Publish, cancellationToken);
                break;
            case AudiobookshelfDeliveryStatus.NeedsReview:
                await ExecutePublishAsync(
                    asset, delivery, confirmed ? PublishIntent.ConfirmedRetry : PublishIntent.Reconcile, cancellationToken);
                break;
            case AudiobookshelfDeliveryStatus.Verifying:
                var work = await workLookup.FindAsync(asset.WorkId, cancellationToken);
                await TryVerifyAsync(
                    delivery, [asset],
                    work?.Title ?? "Unknown title", work?.PrimaryAuthor, cancellationToken);
                break;
        }

        return true;
    }

    public async Task<AudiobookshelfRecoveryOutcome> LinkExistingItemAsync(
        Guid deliveryId, string? itemId, bool confirmed, CancellationToken cancellationToken)
    {
        itemId = itemId?.Trim();
        if (!confirmed || itemId is not { Length: > 0 and <= 128 } ||
            !itemId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            return AudiobookshelfRecoveryOutcome.InvalidSelection;

        var delivery = await repository.FindAsync(deliveryId, cancellationToken);
        if (delivery is null) return AudiobookshelfRecoveryOutcome.NotFound;

        var subjectId = delivery.BundleId ?? delivery.AssetId!.Value;
        await using var lease = await Leases.TryAcquireAsync(subjectId, cancellationToken);
        if (lease is null) return AudiobookshelfRecoveryOutcome.NotHeld;
        await repository.ReloadAsync(delivery, cancellationToken);

        if (delivery.Status == AudiobookshelfDeliveryStatus.Delivered && delivery.ExternalItemId == itemId)
            return AudiobookshelfRecoveryOutcome.Linked;
        if (delivery.Status != AudiobookshelfDeliveryStatus.NeedsReview)
            return AudiobookshelfRecoveryOutcome.NotHeld;

        var bundle = delivery.BundleId is not null;
        IReadOnlyList<MediaAsset> deliveryAssets = bundle
            ? await assets.FindAssetsByBundleIdAsync(subjectId, cancellationToken)
            : await assets.FindAssetAsync(subjectId, cancellationToken) is { } asset ? [asset] : [];
        if (deliveryAssets.Count == 0 || deliveryAssets.Any(asset => asset.StorageState != MediaAssetStorageState.Trusted))
            return AudiobookshelfRecoveryOutcome.AssetsUnavailable;

        var identity = IdentityOf(delivery);
        var work = identity is null ? await workLookup.FindAsync(deliveryAssets[0].WorkId, cancellationToken) : null;
        var title = identity?.Title ?? work?.Title;
        var author = identity?.Author ?? work?.PrimaryAuthor;
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(author))
            return AudiobookshelfRecoveryOutcome.Unverified;

        CandidateBook? item;
        try
        {
            var current = await apiClient.GetUploadTargetAsync(cancellationToken);
            if (current is null || (identity is not null && current.Destination != identity.Target.Destination))
                return AudiobookshelfRecoveryOutcome.DestinationUnavailable;

            item = await apiClient.FindRecoveryItemAsync(identity?.Target ?? current, itemId, cancellationToken);
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken) &&
            exception is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return AudiobookshelfRecoveryOutcome.Unverified;
        }

        var acceptedLanguage = await FindAcceptedLanguageAsync(deliveryAssets[0].AssociatedRequestFormatId, cancellationToken);
        if (item is null || item.ExternalId != itemId ||
            !RecoveryMatcher.StrictTitleAuthorMatches(title, author, item.Title, item.Author) ||
            !LanguageAcceptance.IsAcceptedOrUnspecified(item.Language, acceptedLanguage))
            return AudiobookshelfRecoveryOutcome.Unverified;

        await CompleteDeliveredAsync(delivery, deliveryAssets, itemId, title, subjectId, bundle, cancellationToken);
        await audit.WriteAsync(AuditActions.AudiobookshelfDeliveryLinked, AuditSubjectTypes.AudiobookshelfDelivery,
            deliveryId.ToString(), new { ExternalItemId = itemId, LegacyDelivery = identity is null }, cancellationToken);
        return AudiobookshelfRecoveryOutcome.Linked;
    }

    private static readonly DeterministicBookMatcher RecoveryMatcher = new();

    private async Task ExecutePublishAsync(
        MediaAsset asset, AudiobookshelfDelivery delivery, PublishIntent intent, CancellationToken cancellationToken)
    {
        var uploadAttempted = false;

        try
        {
            AudiobookshelfUploadIdentity identity;
            if (intent == PublishIntent.Publish)
            {
                var work = await workLookup.FindAsync(asset.WorkId, cancellationToken);
                var title = work?.Title ?? "Unknown title";
                var author = work?.PrimaryAuthor;
                var acceptedLanguage = await FindAcceptedLanguageAsync(asset.AssociatedRequestFormatId, cancellationToken);
                var existing = await apiClient.FindExistingItemIdAsync(title, author, cancellationToken, acceptedLanguage);
                if (existing.Decision == BookMatchDecision.Match)
                {
                    await CompleteDeliveredAsync(delivery, [asset], existing.MatchedId!, title, asset.Id, false, cancellationToken);
                    return;
                }

                if (existing.Decision is BookMatchDecision.Ambiguous or BookMatchDecision.LanguageExcluded)
                {
                    // Multiple library items match, or every match was excluded
                    // for language -- guessing one as "already delivered" risks
                    // attaching the wrong edition, so this falls through to a
                    // normal upload instead, same as NoMatch.
                    await AuditMatchAmbiguousAsync(asset.Id, existing.Candidates, cancellationToken);
                }

                var target = await apiClient.GetUploadTargetAsync(cancellationToken);
                if (target is null)
                {
                    await RecordFailureAsync(delivery, AudiobookshelfFailure.NotConfigured(), asset.Id, false, cancellationToken);
                    return;
                }

                identity = new AudiobookshelfUploadIdentity(target, title, author);
                delivery.RecordUploadContext(target.Destination, target.LibraryId, target.FolderId, title, author);
            }
            else
            {
                // An uncertain upload is looked for, and if need be sent again, only as and where it was first sent.
                var held = await ReconcileAsync(delivery, [asset], intent, asset.Id, false, cancellationToken);
                if (held is null)
                {
                    return;
                }

                identity = held;
            }

            await using var content = await stagingStore.OpenAsync(
                MediaAssetStorageState.Trusted, asset.StoredFilename, cancellationToken);
            var filename = PublishingFilenames.BuildTargetFilename(identity.Title, asset.Format);

            // From here an upload may reach Audiobookshelf. Record that before sending, so a crash or a lost answer is
            // remembered as "may have been sent" and never mistaken for a clean slate that is safe to upload into again.
            // The destination and identity were recorded with it, so the item can be found again however settings change.
            if (delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview)
            {
                delivery.ResetForRetry();
            }

            await repository.SaveChangesAsync(cancellationToken);
            uploadAttempted = true;

            var result = await apiClient.UploadToTargetAsync(content, filename, identity, cancellationToken);
            if (!result.Succeeded)
            {
                await RecordFailureAsync(delivery, AudiobookshelfFailure.FromResult(result), asset.Id, false, cancellationToken);
                return;
            }

            // Close the read handle before any possible cleanup delete below --
            // safe to call again when the `await using` above disposes it a
            // second time at scope exit.
            await content.DisposeAsync();

            if (result.ExternalItemId is not null)
            {
                delivery.MarkDelivered(result.ExternalItemId, clock.UtcNow);
                await MarkRequestFormatAvailableAsync(asset.AssociatedRequestFormatId, identity.Title, cancellationToken);
                ArchiveTrusted([asset]);
            }
            else
            {
                delivery.MarkVerifying();
            }

            await repository.SaveChangesAsync(cancellationToken);
            await AuditPublishedAsync(asset.Id, cancellationToken);

            if (delivery.Status == AudiobookshelfDeliveryStatus.Verifying)
            {
                await TryVerifyAsync(delivery, [asset], identity.Title, identity.Author, cancellationToken);
            }
            else
            {
                await DeleteTrustedBytesAsync([asset], cancellationToken);
            }
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            await RecordFailureAsync(
                delivery, ClassifyFailure(delivery, exception, uploadAttempted, cancellationToken),
                asset.Id, false, cancellationToken);
        }
    }

    /// <summary>
    /// Publishes every track of one multi-file acquisition (e.g. a chaptered
    /// Gutenberg audiobook) as a single Audiobookshelf upload, once all have
    /// reached Trusted. Only <see cref="ApprovalService"/> calls this, and
    /// only after confirming every sibling is Trusted.
    /// </summary>
    public async Task PublishBundleAsync(IReadOnlyList<MediaAsset> tracks, CancellationToken cancellationToken)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null || !settings.IsEnabled)
        {
            return;
        }

        var bundleId = tracks[0].BundleId!.Value;

        // The last two tracks of a set can be approved at the same moment, and each then asks for the whole bundle to
        // be published (see ApprovalService). Audiobookshelf only lists an uploaded item after a scan, so the
        // "already there?" lookup cannot tell the second request that the first has uploaded. Serialize per bundle and
        // let the persisted delivery decide: once it is Verifying, Delivered or held for review the upload has already
        // been sent (or may have been), and only Recheck may look into it.
        await using var lease = await Leases.AcquireAsync(bundleId, cancellationToken);

        var delivery = await repository.FindByBundleIdAsync(bundleId, cancellationToken);
        if (delivery is null)
        {
            delivery = AudiobookshelfDelivery.ForBundle(bundleId, clock.UtcNow);
            repository.Add(delivery);
        }
        else if (!await CanPublishExistingAsync(delivery, cancellationToken))
        {
            return;
        }

        await ExecuteBundlePublishAsync(tracks, delivery, PublishIntent.Publish, cancellationToken);
    }

    private async Task ExecuteBundlePublishAsync(
        IReadOnlyList<MediaAsset> tracks, AudiobookshelfDelivery delivery, PublishIntent intent, CancellationToken cancellationToken)
    {
        var bundleId = tracks[0].BundleId!.Value;
        var uploadAttempted = false;

        try
        {
            AudiobookshelfUploadIdentity identity;
            if (intent == PublishIntent.Publish)
            {
                var work = await workLookup.FindAsync(tracks[0].WorkId, cancellationToken);
                var title = work?.Title ?? "Unknown title";
                var author = work?.PrimaryAuthor;
                var acceptedLanguage = await FindAcceptedLanguageAsync(tracks[0].AssociatedRequestFormatId, cancellationToken);
                var existing = await apiClient.FindExistingItemIdAsync(title, author, cancellationToken, acceptedLanguage);
                if (existing.Decision == BookMatchDecision.Match)
                {
                    await CompleteDeliveredAsync(delivery, tracks, existing.MatchedId!, title, bundleId, true, cancellationToken);
                    return;
                }

                if (existing.Decision is BookMatchDecision.Ambiguous or BookMatchDecision.LanguageExcluded)
                {
                    await AuditMatchAmbiguousAsync(bundleId, existing.Candidates, cancellationToken);
                }

                var target = await apiClient.GetUploadTargetAsync(cancellationToken);
                if (target is null)
                {
                    await RecordFailureAsync(delivery, AudiobookshelfFailure.NotConfigured(), bundleId, true, cancellationToken);
                    return;
                }

                identity = new AudiobookshelfUploadIdentity(target, title, author);
                delivery.RecordUploadContext(target.Destination, target.LibraryId, target.FolderId, title, author);
            }
            else
            {
                var held = await ReconcileAsync(delivery, tracks, intent, bundleId, true, cancellationToken);
                if (held is null)
                {
                    return;
                }

                identity = held;
            }

            var orderedTracks = tracks.OrderBy(track => track.BundleSequence).ToArray();
            var openStreams = new List<Stream>(orderedTracks.Length);
            var shouldDeleteAfterUpload = false;
            try
            {
                var uploadTracks = new List<(Stream Content, string Filename)>(orderedTracks.Length);
                foreach (var track in orderedTracks)
                {
                    var content = await stagingStore.OpenAsync(
                        MediaAssetStorageState.Trusted, track.StoredFilename, cancellationToken);
                    openStreams.Add(content);
                    var filename = PublishingFilenames.BuildBundleTrackFilename(
                        identity.Title, track.Format, track.BundleSequence ?? 1);
                    uploadTracks.Add((content, filename));
                }

                // See ExecutePublishAsync: remembered as "may have been sent" before a single byte goes out.
                if (delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview)
                {
                    delivery.ResetForRetry();
                }

                await repository.SaveChangesAsync(cancellationToken);
                uploadAttempted = true;

                var result = await apiClient.UploadBundleToTargetAsync(uploadTracks, identity, cancellationToken);
                if (!result.Succeeded)
                {
                    await RecordFailureAsync(delivery, AudiobookshelfFailure.FromResult(result), bundleId, true, cancellationToken);
                    return;
                }

                if (result.ExternalItemId is not null)
                {
                    delivery.MarkDelivered(result.ExternalItemId, clock.UtcNow);
                    await MarkRequestFormatAvailableAsync(tracks[0].AssociatedRequestFormatId, identity.Title, cancellationToken);
                    ArchiveTrusted(orderedTracks);
                }
                else
                {
                    delivery.MarkVerifying();
                }

                await repository.SaveChangesAsync(cancellationToken);
                await AuditBundlePublishedAsync(bundleId, cancellationToken);

                if (delivery.Status == AudiobookshelfDeliveryStatus.Verifying)
                {
                    await TryVerifyAsync(delivery, orderedTracks, identity.Title, identity.Author, cancellationToken);
                }
                else
                {
                    // Deferred past the stream-closing `finally` below -- the
                    // upload streams opened from the Trusted zone above must
                    // be closed before their backing files can be deleted.
                    shouldDeleteAfterUpload = true;
                }
            }
            finally
            {
                foreach (var stream in openStreams)
                {
                    await stream.DisposeAsync();
                }
            }

            if (shouldDeleteAfterUpload)
            {
                await DeleteTrustedBytesAsync(orderedTracks, cancellationToken);
            }
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            await RecordFailureAsync(
                delivery, ClassifyFailure(delivery, exception, uploadAttempted, cancellationToken),
                bundleId, true, cancellationToken);
        }
    }

    /// <summary>
    /// Checks an uncertain upload against the library before anything is sent again, using only where and as what it was sent
    /// (recorded before the upload went out), never today's settings or the work's current title. The evidence is the one item
    /// stored in the exact folder that upload would have created, in its own library and folder; a matching title alone never
    /// counts. A found item completes the delivery. Anything else leaves it held: nothing found is not proof the upload failed
    /// (Audiobookshelf lists an upload only after a scan), several items at that folder cannot be told apart, an unreachable or
    /// unreliable listing proves nothing, and a delivery that never recorded its identity cannot be checked at all.
    /// </summary>
    /// <returns>
    /// The identity to upload again with, only when an administrator confirmed, the library was read completely and holds no
    /// such item, and the destination is still the one the upload was sent to; otherwise null and nothing is uploaded.
    /// </returns>
    private async Task<AudiobookshelfUploadIdentity?> ReconcileAsync(
        AudiobookshelfDelivery delivery,
        IReadOnlyList<MediaAsset> deliveryAssets,
        PublishIntent intent,
        Guid subjectId,
        bool isBundle,
        CancellationToken cancellationToken)
    {
        if (IdentityOf(delivery) is not { } identity)
        {
            await HoldAsync(delivery, AudiobookshelfFailure.UploadIdentityMissing(), subjectId, isBundle, cancellationToken);
            return null;
        }

        UploadedItemLookup lookup;
        try
        {
            lookup = await apiClient.FindUploadedItemAsync(identity, cancellationToken);
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            // The library could not be searched, which says nothing about whether the item is there: stay held.
            return null;
        }

        switch (lookup.Kind)
        {
            case UploadedItemLookupKind.Found:
                await CompleteDeliveredAsync(delivery, deliveryAssets, lookup.ItemId!, identity.Title, subjectId, isBundle, cancellationToken);
                return null;
            case UploadedItemLookupKind.Ambiguous:
                await HoldAsync(
                    delivery, AudiobookshelfFailure.AmbiguousUpload(lookup.Detail), subjectId, isBundle, cancellationToken,
                    auditAmbiguity: true);
                return null;
            case UploadedItemLookupKind.Undeterminable:
                await HoldAsync(
                    delivery, AudiobookshelfFailure.UploadIdentityUnreliable(lookup.Detail), subjectId, isBundle, cancellationToken);
                return null;
            default:
                if (intent != PublishIntent.ConfirmedRetry)
                {
                    return null;
                }

                // The library holds nothing there and an administrator accepted a possible duplicate. The upload still goes only
                // where the original went: a different server, library or folder is held, never silently used instead.
                var current = await apiClient.GetUploadTargetAsync(cancellationToken);
                if (current != identity.Target)
                {
                    await HoldAsync(delivery, AudiobookshelfFailure.DestinationChanged(), subjectId, isBundle, cancellationToken);
                    return null;
                }

                return identity;
        }
    }

    /// <summary>The destination and title/author a delivery was sent as, or null when they were never recorded (an older delivery).</summary>
    private static AudiobookshelfUploadIdentity? IdentityOf(AudiobookshelfDelivery delivery) =>
        delivery.HasUploadContext
            ? new AudiobookshelfUploadIdentity(
                new AudiobookshelfUploadTarget(delivery.UploadDestination!, delivery.UploadLibraryId!, delivery.UploadFolderId!),
                delivery.UploadTitle!,
                delivery.UploadAuthor)
            : null;

    /// <summary>
    /// Keeps (or puts) a delivery in review with this explanation. An unchanged explanation is not saved or audited again, so a
    /// periodic recheck of a delivery that cannot be resolved does not grow the log.
    /// </summary>
    private async Task HoldAsync(
        AudiobookshelfDelivery delivery,
        AudiobookshelfFailure failure,
        Guid subjectId,
        bool isBundle,
        CancellationToken cancellationToken,
        bool auditAmbiguity = false)
    {
        if (delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview && delivery.FailureReason == failure.Message)
        {
            return;
        }

        delivery.MarkNeedsReview(failure.Message);
        await repository.SaveChangesAsync(cancellationToken);
        if (auditAmbiguity)
        {
            await AuditMatchAmbiguousAsync(subjectId, [], cancellationToken);
        }

        await (isBundle
            ? AuditBundlePublishFailedAsync(subjectId, failure, cancellationToken)
            : AuditPublishFailedAsync(subjectId, failure, cancellationToken));
    }

    /// <summary>
    /// The item is in the library: mark the delivery and the request format done, archive the trusted copies and stop any other
    /// provider still downloading the format. Cleanup runs only after the Delivered/Archived state is durably saved.
    /// </summary>
    private async Task CompleteDeliveredAsync(
        AudiobookshelfDelivery delivery,
        IReadOnlyList<MediaAsset> deliveryAssets,
        string externalItemId,
        string title,
        Guid subjectId,
        bool isBundle,
        CancellationToken cancellationToken)
    {
        delivery.MarkDelivered(externalItemId, clock.UtcNow);
        await MarkRequestFormatAvailableAsync(deliveryAssets[0].AssociatedRequestFormatId, title, cancellationToken);
        ArchiveTrusted(deliveryAssets);
        await repository.SaveChangesAsync(cancellationToken);
        await CancelRemainingDownloadsAsync(
            deliveryAssets[0].AssociatedRequestFormatId, [.. deliveryAssets.Select(item => item.Id)], cancellationToken);
        await (isBundle ? AuditBundlePublishedAsync(subjectId, cancellationToken) : AuditPublishedAsync(subjectId, cancellationToken));
        await DeleteTrustedBytesAsync(deliveryAssets, cancellationToken);
    }

    /// <summary>
    /// A delivery held for review that fails before anything is sent (the check itself broke) stays held: it was never shown
    /// to be safe to upload again.
    /// </summary>
    private static AudiobookshelfFailure ClassifyFailure(
        AudiobookshelfDelivery delivery, Exception exception, bool uploadAttempted, CancellationToken cancellationToken) =>
        !uploadAttempted && delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview
            ? AudiobookshelfFailure.HeldCheckFailed(exception)
            : AudiobookshelfFailure.FromException(exception, uploadAttempted, cancellationToken);

    /// <summary>
    /// Stores why a publish did not complete. A failure that certainly sent nothing is <c>Failed</c> and safe to retry; one
    /// that may have reached Audiobookshelf is <c>NeedsReview</c>. A delivery already marked Delivered is never downgraded.
    /// </summary>
    private async Task RecordFailureAsync(
        AudiobookshelfDelivery delivery, AudiobookshelfFailure failure, Guid subjectId, bool isBundle, CancellationToken cancellationToken)
    {
        if (delivery.Status == AudiobookshelfDeliveryStatus.Delivered)
        {
            return;
        }

        if (failure.OutcomeUncertain)
        {
            delivery.MarkNeedsReview(failure.Message);
        }
        else
        {
            delivery.MarkFailed(failure.Message, clock.UtcNow);
        }

        await repository.SaveChangesAsync(cancellationToken);
        await (isBundle
            ? AuditBundlePublishFailedAsync(subjectId, failure, cancellationToken)
            : AuditPublishFailedAsync(subjectId, failure, cancellationToken));
    }

    /// <summary>
    /// A cancelled token means the caller gave up and the pass should unwind. An <see cref="OperationCanceledException"/> with
    /// the token still live is <c>HttpClient.Timeout</c> firing, which is a failure to record, not a cancellation.
    /// </summary>
    private static bool IsCallerCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

    private async Task TryVerifyAsync(
        AudiobookshelfDelivery delivery, IReadOnlyList<MediaAsset> assets, string title, string? author, CancellationToken cancellationToken)
    {
        try
        {
            var acceptedLanguage = await FindAcceptedLanguageAsync(assets[0].AssociatedRequestFormatId, cancellationToken);
            var result = await apiClient.FindExistingItemIdAsync(title, author, cancellationToken, acceptedLanguage);
            if (result.Decision == BookMatchDecision.Match)
            {
                delivery.MarkDelivered(result.MatchedId!, clock.UtcNow);
                await MarkRequestFormatAvailableAsync(assets[0].AssociatedRequestFormatId, title, cancellationToken);
                ArchiveTrusted(assets);
                await repository.SaveChangesAsync(cancellationToken);
                await CancelRemainingDownloadsAsync(assets[0].AssociatedRequestFormatId, [.. assets.Select(item => item.Id)], cancellationToken);

                // Cleanup runs only after the Delivered/Archived state is
                // durably saved -- see DeleteTrustedBytesAsync.
                await DeleteTrustedBytesAsync(assets, cancellationToken);
            }
            else if (result.Decision is BookMatchDecision.Ambiguous or BookMatchDecision.LanguageExcluded)
            {
                // Left Verifying -- genuine ambiguity, not a bug to guess past.
                await AuditMatchAmbiguousAsync(assets[0].Id, result.Candidates, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Best-effort: leave Verifying for a later manual recheck.
        }
    }

    /// <summary>Moves every given asset from Trusted to Archived, in memory only -- the caller saves.</summary>
    private void ArchiveTrusted(IReadOnlyList<MediaAsset> assets)
    {
        foreach (var asset in assets)
        {
            asset.TransitionStorageState(MediaAssetStorageState.Archived, clock.UtcNow);
        }
    }

    /// <summary>
    /// Permanently removes each asset's local trusted copy once Audiobookshelf
    /// has confirmed delivery — docs/01 §13's "remove local media copy." Every
    /// asset is already Archived and saved by the time this runs, so a
    /// cleanup failure here is a leftover-file nuisance for an operator to
    /// notice, never a reason to roll back or retry an otherwise-successful
    /// publish.
    /// </summary>
    private async Task DeleteTrustedBytesAsync(IReadOnlyList<MediaAsset> assets, CancellationToken cancellationToken)
    {
        foreach (var asset in assets)
        {
            try
            {
                await stagingStore.DeleteAsync(MediaAssetStorageState.Trusted, asset.StoredFilename, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await audit.WriteAsync(
                    AuditActions.AssetArchiveCleanupFailed,
                    AuditSubjectTypes.MediaAsset,
                    asset.Id.ToString(),
                    new { asset.Id, Destination = "audiobookshelf", Reason = exception.Message },
                    cancellationToken);
            }
        }
    }

    /// <summary>
    /// The language the requester already explicitly accepted for this
    /// specific format, if any. Verification must match this language after
    /// alias normalization; null retains the English-or-unspecified default.
    /// </summary>
    private async Task<string?> FindAcceptedLanguageAsync(Guid requestFormatId, CancellationToken cancellationToken)
    {
        var request = await requestFulfillment.FindByFormatIdAsync(requestFormatId, cancellationToken);
        return request?.Formats.SingleOrDefault(format => format.Id == requestFormatId)?.AcceptedLanguage;
    }

    private async Task MarkRequestFormatAvailableAsync(
        Guid requestFormatId, string title, CancellationToken cancellationToken)
    {
        var request = await requestFulfillment.FindByFormatIdAsync(requestFormatId, cancellationToken);
        if (request is null)
        {
            return;
        }

        var previouslySatisfied = request.SatisfiedRequesterIds.ToHashSet();
        request.MarkFormatAvailable(requestFormatId, clock.UtcNow);
        foreach (var requesterId in request.SatisfiedRequesterIds.Except(previouslySatisfied))
            await notifications.RecordRequestStatusForUserAsync(
                requesterId, request.Id, title, RequestStatus.Available, cancellationToken);
    }

    /// <summary>The format is in the library: stop any other provider still downloading it. Never fails the publish.</summary>
    private async Task CancelRemainingDownloadsAsync(
        Guid requestFormatId, IReadOnlyCollection<Guid> deliveredAssetIds, CancellationToken cancellationToken)
    {
        if (remainingDownloads is null)
        {
            return;
        }

        try
        {
            await remainingDownloads.CancelRemainingAsync(requestFormatId, deliveredAssetIds, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Best effort: a copy that still arrives is caught by the pre-upload existing-item check.
        }
    }

    private Task AuditPublishedAsync(Guid assetId, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            AuditActions.AssetPublished,
            AuditSubjectTypes.MediaAsset,
            assetId.ToString(),
            new { AssetId = assetId, Destination = "audiobookshelf" },
            cancellationToken);

    private Task AuditPublishFailedAsync(Guid assetId, AudiobookshelfFailure failure, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            AuditActions.AssetPublishFailed,
            AuditSubjectTypes.MediaAsset,
            assetId.ToString(),
            new
            {
                AssetId = assetId,
                Destination = "audiobookshelf",
                Reason = failure.Message,
                Kind = failure.Kind.ToString(),
                failure.OutcomeUncertain
            },
            cancellationToken);

    private Task AuditBundlePublishedAsync(Guid bundleId, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            AuditActions.AssetPublished,
            AuditSubjectTypes.MediaAsset,
            bundleId.ToString(),
            new { BundleId = bundleId, Destination = "audiobookshelf" },
            cancellationToken);

    private Task AuditBundlePublishFailedAsync(Guid bundleId, AudiobookshelfFailure failure, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            AuditActions.AssetPublishFailed,
            AuditSubjectTypes.MediaAsset,
            bundleId.ToString(),
            new
            {
                BundleId = bundleId,
                Destination = "audiobookshelf",
                Reason = failure.Message,
                Kind = failure.Kind.ToString(),
                failure.OutcomeUncertain
            },
            cancellationToken);

    private Task AuditMatchAmbiguousAsync(
        Guid subjectId, IReadOnlyList<CandidateBook> candidates, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            AuditActions.AssetMatchAmbiguous,
            AuditSubjectTypes.MediaAsset,
            subjectId.ToString(),
            new { SubjectId = subjectId, Destination = "audiobookshelf", Candidates = candidates },
            cancellationToken);
}

public enum AudiobookshelfRecoveryOutcome
{
    Linked,
    InvalidSelection,
    NotFound,
    NotHeld,
    AssetsUnavailable,
    DestinationUnavailable,
    Unverified
}
