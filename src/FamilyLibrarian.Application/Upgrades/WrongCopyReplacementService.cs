using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Upgrades;

/// <summary>
/// Carries out an administrator's approval of "this delivered copy is the wrong book". A user (or an administrator) reports it with the
/// "wrong book or need a different version" form, which records a replacement request for review. Approving that request takes the wrong
/// copy out of the library, rules its release out, and puts the original request back in the queue so the ordinary search runs again.
/// </summary>
/// <remarks>
/// The old copy is removed first, at approval, by owner decision. If the library will not confirm it can remove it, nothing is changed and
/// the administrator is told why. If it confirms and then fails on a later format, the formats already removed are back in the queue and
/// only the rest are still to do. The administrator may then delete the copy in the
/// library and say so, which carries on without that confirmation. The report itself is closed, not requeued: a
/// specific-version request can never enter automatic acquisition.
/// </remarks>
public sealed class WrongCopyReplacementService(
    IRequestRepository requests,
    ILibraryUpgradeStore store,
    ISecurityEvaluationRepository assets,
    LibraryUpgradeService library,
    ICurrentUser currentUser,
    ICurrentAdministrator administrator,
    IAuditWriter audit,
    IClock clock,
    NotificationService notifications,
    SupervisedSearchService? discovery = null)
{
    public Task<LibraryUpgradeAdminResult> ApproveAsync(Guid reportRequestId, CancellationToken cancellationToken) =>
        ApproveAsync(reportRequestId, removedByHand: false, cancellationToken);

    public async Task<LibraryUpgradeAdminResult> ApproveAsync(
        Guid reportRequestId, bool removedByHand, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } adminId || !administrator.IsAdministrator) return LibraryUpgradeAdminResult.ForbiddenResult();
        var report = await requests.FindRequestForAdminAsync(reportRequestId, cancellationToken);
        if (report is null) return LibraryUpgradeAdminResult.Missing();
        if (report is not { RequiresManualFulfillment: true, VersionKind: "Replacement", Status: RequestStatus.NeedsReview })
            return LibraryUpgradeAdminResult.Invalid("Only an open wrong-copy report can be approved.");

        var copies = new List<(DeliveredCopy Copy, MediaAsset Asset)>();
        var alreadyReplaced = false;
        foreach (var mediaType in report.Formats.Select(format => format.MediaType).Distinct())
        {
            // Whatever is there now is not the copy that was reported, and may be the good one that replaced it.
            if (await store.WasWrongCopyRemovedSinceAsync(report.WorkId, mediaType, report.CreatedAtUtc, cancellationToken))
            {
                alreadyReplaced = true;
                continue;
            }

            if (await store.FindDeliveredCopyAsync(report.WorkId, mediaType, cancellationToken) is not { } copy) continue;
            var asset = await assets.FindAssetAsync(copy.AssetId, cancellationToken);
            if (asset is not null) copies.Add((copy, asset));
        }

        if (copies.Count == 0 && !alreadyReplaced)
            return LibraryUpgradeAdminResult.Invalid("No delivered copy of this book is on record, so there is nothing to replace.");

        var reporters = report.Participants.Select(participant => participant.UserId).ToArray();
        var told = new List<BookRequest>();
        if (await ReplaceAsync(copies, reportRequestId, adminId, removedByHand, told, cancellationToken) is { } refusal)
        {
            await NotifyAsync(told, reporters, cancellationToken);
            return refusal;
        }

        var now = clock.UtcNow;
        report.TransitionTo(RequestStatus.Cancelled, adminId,
            "Replacement approved: the wrong copy was removed and the book is being looked for again.", now);
        await requests.SaveChangesAsync(cancellationToken);
        await NotifyAsync(told, reporters, cancellationToken);
        return LibraryUpgradeAdminResult.Ok();
    }

    /// <summary>
    /// An administrator's own finding on someone's request: the chosen delivered formats are removed and looked for again,
    /// on that request, without a separate report.
    /// </summary>
    public Task<LibraryUpgradeAdminResult> ReplaceForRequestAsync(
        Guid requestId, IReadOnlyCollection<Guid> requestFormatIds, CancellationToken cancellationToken) =>
        ReplaceForRequestAsync(requestId, requestFormatIds, removedByHand: false, cancellationToken);

    public async Task<LibraryUpgradeAdminResult> ReplaceForRequestAsync(
        Guid requestId, IReadOnlyCollection<Guid> requestFormatIds, bool removedByHand, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestFormatIds);
        if (currentUser.UserId is not { } adminId || !administrator.IsAdministrator) return LibraryUpgradeAdminResult.ForbiddenResult();
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null) return LibraryUpgradeAdminResult.Missing();

        var chosen = request.Formats.Where(format => requestFormatIds.Contains(format.Id)).ToArray();
        if (request.RequiresManualFulfillment || !(request.Status == RequestStatus.Available || request.IsActive) ||
            chosen.Length == 0 || chosen.Any(format => format.Status != RequestFormatStatus.Available))
            return LibraryUpgradeAdminResult.Invalid("Choose a delivered format of this request to replace.");

        var copies = new List<(DeliveredCopy Copy, MediaAsset Asset)>();
        foreach (var format in chosen)
        {
            var copy = await store.FindDeliveredCopyAsync(request.WorkId, format.MediaType, cancellationToken);
            var asset = copy?.RequestFormatId == format.Id ? await assets.FindAssetAsync(copy.AssetId, cancellationToken) : null;
            if (copy is null || asset is null)
                return LibraryUpgradeAdminResult.Invalid(
                    $"The library's {format.MediaType.ToString().ToLowerInvariant()} of this book was not delivered by this request.");
            copies.Add((copy, asset));
        }

        var told = new List<BookRequest>();
        if (await ReplaceAsync(copies, requestId, adminId, removedByHand, told, cancellationToken) is { } refusal)
        {
            await NotifyAsync(told, [], cancellationToken);
            return refusal;
        }

        var now = clock.UtcNow;
        // A report still open for the same copy would, if approved later, remove the good one that replaces it.
        var replaced = chosen.Select(format => format.MediaType).ToHashSet();
        foreach (var participant in request.Participants.Select(item => item.UserId).Append(adminId).Distinct().ToArray())
        {
            foreach (var report in (await requests.GetActiveRequestsForWorkAsync(participant, request.WorkId, cancellationToken))
                .Where(item => item is { RequiresManualFulfillment: true, VersionKind: "Replacement", IsActive: true } &&
                    item.Formats.All(format => replaced.Contains(format.MediaType))))
            {
                report.TransitionTo(RequestStatus.Cancelled, adminId, "The wrong copy was already removed by an administrator.", now);
            }
        }

        await requests.SaveChangesAsync(cancellationToken);
        await NotifyAsync(told, [], cancellationToken);
        return LibraryUpgradeAdminResult.Ok();
    }

    /// <summary>Delivered copies of a work that belong to somebody other than only the current administrator.</summary>
    public async Task<IReadOnlyList<(Guid RequestId, RequestMediaType MediaType)>> DeliveredForOthersAsync(
        Guid workId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } adminId || !administrator.IsAdministrator) return [];
        var found = new List<(Guid, RequestMediaType)>();
        foreach (var mediaType in Enum.GetValues<RequestMediaType>())
        {
            if (await store.FindDeliveredCopyAsync(workId, mediaType, cancellationToken) is not { } copy) continue;
            var request = await requests.FindRequestForAdminAsync(copy.RequestId, cancellationToken);
            if (request is not null && request.Participants.Any(participant => participant.UserId != adminId))
                found.Add((request.Id, mediaType));
        }

        return found;
    }

    // Every copy must be removable before any is removed, unless the administrator has removed what could not be. Each copy is
    // removed and put back in the queue together, so a later copy that fails leaves the earlier ones being looked for again.
    private async Task<LibraryUpgradeAdminResult?> ReplaceAsync(
        IReadOnlyList<(DeliveredCopy Copy, MediaAsset Asset)> copies, Guid sourceRequestId, Guid adminId,
        bool removedByHand, List<BookRequest> reopened, CancellationToken cancellationToken)
    {
        if (!removedByHand)
        {
            foreach (var (_, asset) in copies)
            {
                if (await library.CheckRetractableAsync(asset, cancellationToken) is { } refusal)
                    return LibraryUpgradeAdminResult.NotRemoved($"The {NameOf(asset)} copy cannot be removed: {refusal}");
            }
        }

        var removed = string.Empty;
        foreach (var (copy, asset) in copies)
        {
            var failure = await TryRetractAsync(asset, cancellationToken);
            if (failure is not null && !removedByHand)
                return LibraryUpgradeAdminResult.NotRemoved($"{removed}The {NameOf(asset)} copy could not be removed: {failure}");
            var now = clock.UtcNow;
            var files = asset.BundleId is { } bundleId ? await assets.FindAssetsByBundleIdAsync(bundleId, cancellationToken) : [asset];
            foreach (var file in files)
            {
                file.MarkRuledOut(now);
                if (file.StorageState == MediaAssetStorageState.Archived) file.TransitionStorageState(MediaAssetStorageState.Destroyed, now);
            }

            var original = await ReopenAsync(copy, adminId, now, cancellationToken);
            // The stores share one unit of work: the file's end and the format's return to the queue are saved together.
            await requests.SaveChangesAsync(cancellationToken);
            if (original is not null && !reopened.Contains(original)) reopened.Add(original);
            removed += $"The {NameOf(asset)} copy was removed. ";
            await audit.WriteAsync(AuditActions.WrongCopyReplaced, AuditSubjectTypes.BookRequest, copy.RequestId.ToString(),
                new { ReportRequestId = sourceRequestId, copy.RequestFormatId, copy.AssetId, ActorUserId = adminId, RemovedByHand = failure is not null }, cancellationToken);
        }

        return null;
    }

    private static string NameOf(MediaAsset asset) => asset.MediaType.ToString().ToLowerInvariant();

    private async Task<string?> TryRetractAsync(MediaAsset asset, CancellationToken cancellationToken)
    {
        try
        {
            return await library.RetractAsync(asset, cancellationToken);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return "The library could not be reached.";
        }
    }

    private async Task<BookRequest?> ReopenAsync(
        DeliveredCopy copy, Guid adminId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var original = await requests.FindRequestForAdminAsync(copy.RequestId, cancellationToken);
        if (original is null || !(original.Status == RequestStatus.Available || original.IsActive)) return null;
        if (copy.ProviderId is not null && copy.CandidateReference is not null)
            original.RecordAutomaticCandidateFailure(copy.RequestFormatId, copy.ProviderId, copy.CandidateReference,
                "Replaced by an administrator: it was the wrong book.", now, copy.Fingerprint);
        original.ReopenForReplacement([copy.RequestFormatId], adminId,
            "An administrator approved replacing the delivered copy, which was the wrong book.", now);
        if (discovery is not null)
            await discovery.QueueAsync(original, [original.Formats.Single(format => format.Id == copy.RequestFormatId).MediaType], cancellationToken);
        return original;
    }

    // Everyone waiting on a reopened request, and whoever reported it.
    private async Task NotifyAsync(
        IReadOnlyList<BookRequest> reopened, IReadOnlyList<Guid> reporters, CancellationToken cancellationToken)
    {
        foreach (var request in reopened)
        {
            foreach (var userId in request.Participants.Select(participant => participant.UserId).Union(reporters))
            {
                if (await requests.FindViewAsync(request.Id, request.Participants.First().UserId, cancellationToken) is { } view)
                    await notifications.RecordWrongCopyRemovedAsync(userId, request.Id, view.WorkTitle, cancellationToken);
            }
        }
    }
}
