using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Security;

namespace FamilyLibrarian.Application.Requests;

/// <summary>
/// Requester-safe progress for one requested format.
/// </summary>
/// <remarks>
/// This deliberately describes the workflow stage rather than exposing an
/// uploaded filename, scanner output, destination error, or librarian-only
/// review note.
/// </remarks>
public sealed record RequestFormatProgressView(string Code, string Description);

/// <summary>
/// Converts internal asset, security, and publishing states into the small,
/// stable set of progress messages shown to the requester.
/// </summary>
public static class RequestFormatProgress
{
    public const string FileRemovedCode = "FileRemoved";

    public static readonly RequestFormatProgressView AwaitingSource = new(
        "AwaitingSource", "No source has this yet. The request stays open and is checked again automatically.");

    public static readonly RequestFormatProgressView QuestionOpen = new("AcquisitionQuestionOpen", "A question about this copy is waiting for an answer.");
    /// <param name="providerJobState">
    /// The active <see cref="ProviderAcquisitionJob"/>'s lifecycle
    /// state, when one exists for this format and <paramref name="assetState"/>
    /// is still <c>null</c> -- no file exists yet, so none of the
    /// asset/security/publishing states below apply. Checked before
    /// <paramref name="assetState"/>'s own switch so a job that is
    /// <c>waiting</c>/<c>user-interaction</c> or simply still running shows
    /// real progress instead of the bare "Requested" state.
    /// </param>
    public static RequestFormatProgressView? Describe(
        MediaAssetStorageState? assetState,
        SecurityEvaluationStatus? securityStatus,
        LibraryImportStatus? libraryImportStatus,
        AudiobookshelfDeliveryStatus? deliveryStatus,
        ProviderAcquisitionJobLifecycleState? providerJobState = null,
        string? providerJobPhase = null,
        bool providerJobAdvancingToNextCandidate = false,
        bool assetRuledOut = false,
        bool requestInReview = false)
    {
        if (assetState is null && providerJobState is not null)
        {
            return DescribeProviderJob(providerJobState.Value, providerJobPhase, providerJobAdvancingToNextCandidate, requestInReview);
        }

        // A held copy the search has already ruled out needs no identification: either the search is still looking,
        // or it ran out of copies and a librarian has to choose a source. On the lab a German copy ruled out for its
        // language read "needs librarian identification", which sent the reader to the wrong task.
        if (assetState == MediaAssetStorageState.Unmatched && assetRuledOut)
        {
            return requestInReview
                ? Stage("NoAcceptableCopy", "No acceptable copy has been found yet; a librarian is choosing a source.")
                : Retrying;
        }

        return assetState switch
        {
            null => null,
        MediaAssetStorageState.Quarantine => Stage(
            "AwaitingSecurityScan",
            "File received — awaiting security scan."),
        MediaAssetStorageState.Processing => DescribeProcessing(securityStatus),
        MediaAssetStorageState.Rejected => Stage(
            "SecurityCheckFailed",
            "The submitted file did not pass security checks."),
        MediaAssetStorageState.Trusted => DescribePublishing(libraryImportStatus, deliveryStatus),
        MediaAssetStorageState.Archived => Stage(
            "Available",
            "Available in the family library."),
        MediaAssetStorageState.Unmatched => Stage(
            "IdentityReviewRequired",
            "The file needs librarian identification before it can be delivered."),
        MediaAssetStorageState.Destroyed => Stage(
            FileRemovedCode,
            "The received file was removed."),
            _ => null
        };
    }

    /// <summary>
    /// A durable job is <c>waiting</c> whenever it needs something external
    /// to proceed (protocol v2 §8) -- most concretely user interaction, but
    /// the state alone is enough to warrant an in-progress treatment
    /// regardless of the exact open-string phase. Provider interaction text
    /// is deliberately not shown here: this projection is also used by
    /// requesters and must not disclose provider-specific details. <c>failed</c> is shown
    /// distinctly (not lumped into ordinary in-progress work) but, like
    /// <see cref="MediaAssetStorageState.Rejected"/>/<c>PublishingNeedsAttention</c>
    /// below, deliberately generic here -- this view is also read by the
    /// plain requester (<c>ListForUserAsync</c>), so the provider's raw error
    /// text belongs only in the admin-only Provider Activity ledger
    /// (<see cref="ProviderAttempt"/>), not on this shared chip.
    /// Any other non-terminal state (<c>queued</c>/<c>running</c>) is
    /// ordinary in-progress work.
    /// </summary>
    private static RequestFormatProgressView DescribeProviderJob(
        ProviderAcquisitionJobLifecycleState state, string? phase, bool advancingToNextCandidate, bool requestInReview) => state switch
    {
        ProviderAcquisitionJobLifecycleState.Running or ProviderAcquisitionJobLifecycleState.Queued
            when ProviderJobPause.IsPaused(phase) => Stage(
                "AcquisitionPaused", "Acquisition is paused and needs the librarian's attention."),
        // An automatic copy failed its checks but the request is still in the
        // automatic queue: Family Librarian is already moving to the next best
        // copy and nothing needs a person. Without this the chip said "needs
        // the librarian's attention" for the minutes between the failure and
        // the next attempt -- an alarm about a step that was working as
        // designed. Generic on purpose: this view is also read by requesters.
        ProviderAcquisitionJobLifecycleState.Failed when advancingToNextCandidate => Retrying,
        // The request has already been handed to a librarian to choose a source, so a red "failed, needs attention" on
        // the copy that led there tells them nothing new (lab: an ebook whose first copy was refused showed it while the
        // request already waited for a choice).
        ProviderAcquisitionJobLifecycleState.Failed when requestInReview => Stage(
            "NoAcceptableCopy", "No acceptable copy has been found yet; a librarian is choosing a source."),
        ProviderAcquisitionJobLifecycleState.Waiting => Stage(
            "AwaitingProviderAction",
            "A librarian is working with the provider to continue this request."),
        ProviderAcquisitionJobLifecycleState.Failed => Stage(
            "AcquisitionFailed",
            "The acquisition failed and needs the librarian's attention."),
        _ => Stage(
            "AcquisitionInProgress",
            "Fetching from the external provider.")
    };

    // Accurate whether the next copy is being fetched now or the sources are asked again later: "trying the next best
    // copy" read as a download in progress while the format was really waiting for tomorrow's check.
    private static readonly RequestFormatProgressView Retrying = Stage(
        "AcquisitionRetrying",
        "That copy didn't pass its checks. Still looking for another copy; nothing needs doing.");

    private static RequestFormatProgressView DescribeProcessing(SecurityEvaluationStatus? securityStatus) =>
        securityStatus switch
        {
            SecurityEvaluationStatus.Passed => Stage(
                "AwaitingApproval",
                "Security checks passed — awaiting approval."),
            SecurityEvaluationStatus.ReviewRequired => Stage(
                "SecurityReviewRequired",
                "Security review is required before delivery."),
            SecurityEvaluationStatus.Failed => Stage(
                "SecurityCheckFailed",
                "The submitted file did not pass security checks."),
            _ => Stage(
                "SecurityScanInProgress",
                "Security checks are in progress.")
        };

    private static RequestFormatProgressView DescribePublishing(
        LibraryImportStatus? libraryImportStatus,
        AudiobookshelfDeliveryStatus? deliveryStatus)
    {
        if (libraryImportStatus is not null)
        {
            return libraryImportStatus switch
            {
                LibraryImportStatus.Publishing => Stage(
                    "Publishing",
                    "Approved — publishing to CWA."),
                LibraryImportStatus.AwaitingVerification => Stage(
                    "AwaitingLibraryVerification",
                    "Uploaded to CWA — waiting for it to appear in the library."),
                LibraryImportStatus.Available => Stage(
                    "Available",
                    "Available in the family library."),
                LibraryImportStatus.Failed => Stage(
                    "PublishingNeedsAttention",
                    "Publishing needs the librarian's attention."),
                _ => Stage("AwaitingPublishing", "Approved — waiting to publish.")
            };
        }

        if (deliveryStatus is not null)
        {
            return deliveryStatus switch
            {
                AudiobookshelfDeliveryStatus.Uploading => Stage(
                    "Publishing",
                    "Approved — publishing to Audiobookshelf."),
                AudiobookshelfDeliveryStatus.Verifying => Stage(
                    "AwaitingLibraryVerification",
                    "Uploaded to Audiobookshelf — waiting for it to appear in the library."),
                AudiobookshelfDeliveryStatus.Delivered => Stage(
                    "Available",
                    "Available in the family library."),
                AudiobookshelfDeliveryStatus.Failed or AudiobookshelfDeliveryStatus.NeedsReview => Stage(
                    "PublishingNeedsAttention",
                    "Publishing needs the librarian's attention."),
                _ => Stage("AwaitingPublishing", "Approved — waiting to publish.")
            };
        }

        return Stage("AwaitingPublishing", "Approved — waiting to publish.");
    }

    private static RequestFormatProgressView Stage(string code, string description) => new(code, description);
}
