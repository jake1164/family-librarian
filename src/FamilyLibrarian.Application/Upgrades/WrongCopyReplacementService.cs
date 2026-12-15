using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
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
/// the administrator is told why, so a refusal never leaves a half-replaced book. The report itself is closed, not requeued: a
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
    SupervisedSearchService? discovery = null)
{
    public async Task<LibraryUpgradeAdminResult> ApproveAsync(Guid reportRequestId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } adminId || !administrator.IsAdministrator) return LibraryUpgradeAdminResult.ForbiddenResult();
        var report = await requests.FindRequestForAdminAsync(reportRequestId, cancellationToken);
        if (report is null) return LibraryUpgradeAdminResult.Missing();
        if (report is not { RequiresManualFulfillment: true, VersionKind: "Replacement", Status: RequestStatus.NeedsReview })
            return LibraryUpgradeAdminResult.Invalid("Only an open wrong-copy report can be approved.");

        var copies = new List<(DeliveredCopy Copy, MediaAsset Asset)>();
        foreach (var mediaType in report.Formats.Select(format => format.MediaType).Distinct())
        {
            if (await store.FindDeliveredCopyAsync(report.WorkId, mediaType, cancellationToken) is not { } copy) continue;
            var asset = await assets.FindAssetAsync(copy.AssetId, cancellationToken);
            if (asset is not null) copies.Add((copy, asset));
        }

        if (copies.Count == 0)
            return LibraryUpgradeAdminResult.Invalid("No delivered copy of this book is on record, so there is nothing to replace.");

        // Every copy must be removable before any is removed.
        foreach (var (_, asset) in copies)
        {
            if (await library.CheckRetractableAsync(asset, cancellationToken) is { } refusal)
                return LibraryUpgradeAdminResult.Invalid($"The {asset.MediaType.ToString().ToLowerInvariant()} copy cannot be removed: {refusal}");
        }

        var now = clock.UtcNow;
        foreach (var (copy, asset) in copies)
        {
            if (await library.RetractAsync(asset, cancellationToken) is { } failure)
                return LibraryUpgradeAdminResult.Invalid($"The {asset.MediaType.ToString().ToLowerInvariant()} copy could not be removed: {failure}");
            var files = asset.BundleId is { } bundleId ? await assets.FindAssetsByBundleIdAsync(bundleId, cancellationToken) : [asset];
            foreach (var file in files)
            {
                file.MarkRuledOut(now);
                if (file.StorageState == MediaAssetStorageState.Archived) file.TransitionStorageState(MediaAssetStorageState.Destroyed, now);
            }

            await assets.SaveChangesAsync(cancellationToken);
            await audit.WriteAsync(AuditActions.WrongCopyReplaced, AuditSubjectTypes.BookRequest, copy.RequestId.ToString(),
                new { ReportRequestId = reportRequestId, copy.RequestFormatId, copy.AssetId, ActorUserId = adminId }, cancellationToken);
        }

        foreach (var group in copies.GroupBy(item => item.Copy.RequestId))
        {
            var original = await requests.FindRequestForAdminAsync(group.Key, cancellationToken);
            if (original is null || original.Status != RequestStatus.Available) continue;
            foreach (var (copy, _) in group)
            {
                if (copy.ProviderId is not null && copy.CandidateReference is not null)
                    original.RecordAutomaticCandidateFailure(copy.RequestFormatId, copy.ProviderId, copy.CandidateReference,
                        "Replaced by an administrator: it was the wrong book.", now, copy.Fingerprint);
            }

            original.ReopenForReplacement([.. group.Select(item => item.Copy.RequestFormatId)], adminId,
                "An administrator approved replacing the delivered copy, which was the wrong book.", now);
            if (discovery is not null)
                await discovery.QueueAsync(original, original.Formats.Where(format => format.Status == RequestFormatStatus.Requested)
                    .Select(format => format.MediaType).ToArray(), cancellationToken);
        }

        report.TransitionTo(RequestStatus.Cancelled, adminId,
            "Replacement approved: the wrong copy was removed and the book is being looked for again.", now);
        await requests.SaveChangesAsync(cancellationToken);
        return LibraryUpgradeAdminResult.Ok();
    }
}
