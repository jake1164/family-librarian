using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Security;

namespace FamilyLibrarian.Infrastructure.Tests.Requests;

[TestClass]
public sealed class RequestFormatProgressTests
{
    [TestMethod]
    [DataRow("paused")]
    [DataRow("paused-disk-space")]
    [DataRow("PAUSED-maintenance")]
    public void ProviderPauseHasRequesterSafeProgress(string phase)
    {
        var result = RequestFormatProgress.Describe(null, null, null, null,
            ProviderAcquisitionJobLifecycleState.Running, phase);
        Assert.IsNotNull(result);
        Assert.AreEqual("AcquisitionPaused", result.Code);
        Assert.DoesNotContain("disk", result.Description, StringComparison.OrdinalIgnoreCase);
        var resumed = RequestFormatProgress.Describe(null, null, null, null,
            ProviderAcquisitionJobLifecycleState.Running, "downloading");
        Assert.IsNotNull(resumed);
        Assert.AreEqual("AcquisitionInProgress", resumed.Code);
    }

    [TestMethod]
    public void SecurityStagesHaveRequesterSafeProgress()
    {
        var cases = new (MediaAssetStorageState AssetState, SecurityEvaluationStatus? SecurityStatus, string Code)[]
        {
            (MediaAssetStorageState.Quarantine, null, "AwaitingSecurityScan"),
            (MediaAssetStorageState.Processing, null, "SecurityScanInProgress"),
            (MediaAssetStorageState.Processing, SecurityEvaluationStatus.Passed, "AwaitingApproval"),
            (MediaAssetStorageState.Processing, SecurityEvaluationStatus.ReviewRequired, "SecurityReviewRequired"),
            (MediaAssetStorageState.Rejected, null, "SecurityCheckFailed")
        };

        foreach (var testCase in cases)
        {
            var result = RequestFormatProgress.Describe(
                testCase.AssetState,
                testCase.SecurityStatus,
                null,
                null);

            Assert.IsNotNull(result);
            Assert.AreEqual(testCase.Code, result.Code);
            Assert.DoesNotContain("filename", result.Description, StringComparison.OrdinalIgnoreCase);
        }
    }

    [TestMethod]
    public void CwaStagesAreShownWithoutDestinationFailureDetails()
    {
        var cases = new (LibraryImportStatus ImportStatus, string Code)[]
        {
            (LibraryImportStatus.Publishing, "Publishing"),
            (LibraryImportStatus.AwaitingVerification, "AwaitingLibraryVerification"),
            (LibraryImportStatus.Failed, "PublishingNeedsAttention")
        };

        foreach (var testCase in cases)
        {
            var result = RequestFormatProgress.Describe(
                MediaAssetStorageState.Trusted,
                SecurityEvaluationStatus.Passed,
                testCase.ImportStatus,
                null);

            Assert.IsNotNull(result);
            Assert.AreEqual(testCase.Code, result.Code);
            Assert.DoesNotContain("error", result.Description, StringComparison.OrdinalIgnoreCase);
        }
    }

    [TestMethod]
    public void AnAudiobookshelfDeliveryHeldForReviewNeedsTheLibrariansAttentionWithoutDestinationDetails()
    {
        var result = RequestFormatProgress.Describe(
            MediaAssetStorageState.Trusted,
            SecurityEvaluationStatus.Passed,
            null,
            AudiobookshelfDeliveryStatus.NeedsReview);

        Assert.IsNotNull(result);
        Assert.AreEqual("PublishingNeedsAttention", result.Code);
        Assert.DoesNotContain("upload", result.Description, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void AWaitingProviderJobIsShownAsAwaitingProviderActionRegardlessOfPhase()
    {
        var result = RequestFormatProgress.Describe(
            assetState: null,
            securityStatus: null,
            libraryImportStatus: null,
            deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Waiting,
            providerJobPhase: "user-interaction");

        Assert.IsNotNull(result);
        Assert.AreEqual("AwaitingProviderAction", result.Code);
        Assert.AreEqual("A librarian is working with the provider to continue this request.", result.Description);
    }

    [TestMethod]
    public void AQueuedOrRunningProviderJobIsShownAsAcquisitionInProgress()
    {
        foreach (var state in new[] { ProviderAcquisitionJobLifecycleState.Queued, ProviderAcquisitionJobLifecycleState.Running })
        {
            var result = RequestFormatProgress.Describe(
                assetState: null,
                securityStatus: null,
                libraryImportStatus: null,
                deliveryStatus: null,
                providerJobState: state,
                providerJobPhase: "downloading");

            Assert.IsNotNull(result);
            Assert.AreEqual("AcquisitionInProgress", result.Code);
        }
    }

    [TestMethod]
    public void AnExistingAssetTakesPrecedenceOverAProviderJobState()
    {
        // Once a MediaAsset exists, the ordinary asset-state pipeline governs
        // -- a provider job lingering in a non-terminal state must never
        // override real, more-advanced progress.
        var result = RequestFormatProgress.Describe(
            MediaAssetStorageState.Quarantine,
            securityStatus: null,
            libraryImportStatus: null,
            deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Running,
            providerJobPhase: "downloading");

        Assert.IsNotNull(result);
        Assert.AreEqual("AwaitingSecurityScan", result.Code);
    }

    [TestMethod]
    public void AFailedJobThatIsAdvancingToTheNextCopyIsNotPresentedAsAFailure()
    {
        var result = RequestFormatProgress.Describe(
            assetState: null,
            securityStatus: null,
            libraryImportStatus: null,
            deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Failed,
            providerJobAdvancingToNextCandidate: true);

        Assert.IsNotNull(result);
        Assert.AreEqual("AcquisitionRetrying", result.Code);
        Assert.Contains("nothing needs doing", result.Description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("librarian", result.Description, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void AFailedJobNotBeingRetriedStillNeedsTheLibrariansAttention()
    {
        var result = RequestFormatProgress.Describe(
            assetState: null,
            securityStatus: null,
            libraryImportStatus: null,
            deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Failed);

        Assert.IsNotNull(result);
        Assert.AreEqual("AcquisitionFailed", result.Code);
    }

    [TestMethod]
    public void TheAdvancingFlagDoesNotChangeAJobThatHasNotFailed()
    {
        var result = RequestFormatProgress.Describe(
            assetState: null,
            securityStatus: null,
            libraryImportStatus: null,
            deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Running,
            providerJobAdvancingToNextCandidate: true);

        Assert.IsNotNull(result);
        Assert.AreEqual("AcquisitionInProgress", result.Code);
    }

    // The lab: a German copy ruled out for its language read "needs librarian identification", which was not the task.
    [TestMethod]
    public void ARuledOutCopyIsNotPresentedAsNeedingIdentification()
    {
        var waiting = RequestFormatProgress.Describe(
            MediaAssetStorageState.Unmatched, SecurityEvaluationStatus.Passed, null, null,
            assetRuledOut: true, requestInReview: false);
        Assert.IsNotNull(waiting);
        Assert.AreEqual("AcquisitionRetrying", waiting.Code);
        Assert.DoesNotContain("identification", waiting.Description, StringComparison.OrdinalIgnoreCase);

        var reviewing = RequestFormatProgress.Describe(
            MediaAssetStorageState.Unmatched, SecurityEvaluationStatus.Passed, null, null,
            assetRuledOut: true, requestInReview: true);
        Assert.IsNotNull(reviewing);
        Assert.AreEqual("NoAcceptableCopy", reviewing.Code);
        Assert.Contains("choosing a source", reviewing.Description, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void AHeldCopyNobodyRuledOutStillNeedsIdentification()
    {
        var result = RequestFormatProgress.Describe(
            MediaAssetStorageState.Unmatched, SecurityEvaluationStatus.Passed, null, null, requestInReview: true);
        Assert.IsNotNull(result);
        Assert.AreEqual("IdentityReviewRequired", result.Code);
    }

    // The lab: an ebook whose first copy was refused showed a red "acquisition failed" while the request was already
    // waiting for a librarian to choose a source.
    [TestMethod]
    public void AFailedJobOnARequestAlreadyInReviewReadsAsWaitingForTheLibrarianNotAsANewFailure()
    {
        var result = RequestFormatProgress.Describe(
            assetState: null, securityStatus: null, libraryImportStatus: null, deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Failed, requestInReview: true);

        Assert.IsNotNull(result);
        Assert.AreEqual("NoAcceptableCopy", result.Code);
    }

    [TestMethod]
    public void AFailedJobOnARequestNotInReviewStillNeedsAttention()
    {
        var result = RequestFormatProgress.Describe(
            assetState: null, securityStatus: null, libraryImportStatus: null, deliveryStatus: null,
            providerJobState: ProviderAcquisitionJobLifecycleState.Failed, requestInReview: false);

        Assert.IsNotNull(result);
        Assert.AreEqual("AcquisitionFailed", result.Code);
    }
}
