using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Acquisition;

/// <summary>Which stage a chosen copy's card is at, and what that stage lets happen to the other copies.</summary>
[TestClass]
public sealed class ProviderCopyCardsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AnUnconfirmedStartOrAPendingWithdrawalClosesTheFormatToOtherCopies()
    {
        var uncertain = Waiting("approval");
        uncertain.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);
        var withdrawing = Waiting("external-action");
        withdrawing.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);

        var confirming = Describe(uncertain);
        var pending = Describe(withdrawing);

        Assert.AreEqual("Confirming", confirming.Stage);
        Assert.AreEqual(ProviderCopyAlternatives.Closed, confirming.Alternatives);
        Assert.AreEqual("Withdrawing", pending.Stage);
        Assert.AreEqual(ProviderCopyAlternatives.Closed, pending.Alternatives);
        Assert.IsTrue(pending.CanRetryWithdrawal);
        Assert.IsFalse(pending.CanCancel);
    }

    [TestMethod]
    [DataRow(ProviderJobApprovalHold.None, "ApprovedWaiting", "Approved, waiting")]
    [DataRow(ProviderJobApprovalHold.Automatic, "ApprovedHeld", "Approved, held")]
    [DataRow(ProviderJobApprovalHold.ActionNeeded, "ApprovedHeldAction", "Approved, needs you")]
    public void AHeldApprovalSaysWhetherItNeedsAnyone(ProviderJobApprovalHold hold, string stage, string label)
    {
        var job = Waiting("external-action");
        job.RecordFormatHold(ProviderJobFormatHold.Approved, null, Now);
        job.RecordApprovalHold(hold, Now);

        var described = Describe(job);

        Assert.AreEqual(stage, described.Stage);
        Assert.AreEqual(label, described.Label);
        Assert.AreEqual(ProviderCopyAlternatives.AcknowledgeToStart, described.Alternatives);
        Assert.IsTrue(described.CanCancel);

        // A withdrawal or an unconfirmed start is told first, whatever the hold was.
        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);
        Assert.AreEqual("Confirming", Describe(job).Stage);
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);
        Assert.AreEqual("Withdrawing", Describe(job).Stage);
    }

    [TestMethod]
    [DataRow(true, false, "Resume waiting, or cancel this copy.")]
    [DataRow(false, false, "does not offer to resume it right now")]
    // Not answering is not the same as offering nothing.
    [DataRow(false, true, "Resume waiting, or cancel this copy.")]
    public void APausedCopyOffersResumingOnlyWhileTheSourceDoes(bool offered, bool unreachable, string expected)
    {
        var job = Waiting("approval");
        var offer = offered
            ? new ProviderApprovalOffer("offer-1", [new("when-free", "Resume waiting", false, null, [], null)])
            : null;
        var live = new ProviderApprovalView(
            job.Id, job.RequestId, job.RequestFormatId, "Example Source", "paused", null, offer, null, null, null, null,
            CanApprove: offered, CannotApproveReason: null, Unreachable: unreachable);

        var stage = ProviderCopyCards.Describe(
            job, new RequestFormatView(job.RequestFormatId, RequestMediaType.Ebook, RequestFormatStatus.Requested, null),
            isCurrentFile: false, live);

        Assert.AreEqual("ApprovalPaused", stage.Stage);
        StringAssert.Contains(stage.Explanation, expected);
        Assert.IsTrue(stage.CanCancel);
    }

    [TestMethod]
    public void ACopyThatEndedBeforeRunningReopensTheFormat()
    {
        var job = Waiting("approval");
        job.RecordFailure("APPROVAL_EXPIRED", "The approval expired.", false, null, null, Now);

        var stage = Describe(job);

        Assert.AreEqual("Ended", stage.Stage);
        Assert.AreEqual("Approval ended", stage.Label);
        Assert.AreEqual(ProviderCopyAlternatives.Open, stage.Alternatives);
    }

    [TestMethod]
    [DataRow("SecurityReviewRequired", "NeedsDecision", ProviderCopyAlternatives.Closed)]
    [DataRow("SecurityScanInProgress", "Validating", ProviderCopyAlternatives.Closed)]
    [DataRow("AwaitingPublishing", "Publishing", ProviderCopyAlternatives.Closed)]
    [DataRow("PublishingNeedsAttention", "PublishingFailed", ProviderCopyAlternatives.Closed)]
    [DataRow("SecurityCheckFailed", "NotUsed", ProviderCopyAlternatives.Open)]
    [DataRow("FileRemoved", "NotUsed", ProviderCopyAlternatives.Open)]
    // The format is being looked for again (for example after a wrong copy was replaced): the old file no longer holds it.
    [DataRow("AwaitingNextCheck", "NotUsed", ProviderCopyAlternatives.Open)]
    [DataRow("AwaitingSource", "NotUsed", ProviderCopyAlternatives.Open)]
    [DataRow("PolicyBlocked", "NotUsed", ProviderCopyAlternatives.Open)]
    public void AReceivedFileFollowsTheFormatsOwnProgress(string code, string stage, ProviderCopyAlternatives alternatives)
    {
        var job = Completed();

        var described = Describe(job, new RequestFormatProgressView(code, code), isCurrentFile: true);

        Assert.AreEqual(stage, described.Stage);
        Assert.AreEqual(alternatives, described.Alternatives);
        Assert.IsNull(described.DeliveryUri);
    }

    [TestMethod]
    // A wrong copy was replaced and other copies now wait for approval: that wait is not about the discarded file.
    [DataRow("AwaitingApproval")]
    [DataRow("SecurityReviewRequired")]
    [DataRow("SecurityScanInProgress")]
    public void ADiscardedFileNeverHoldsTheFormat(string code)
    {
        var job = Completed();
        var format = new RequestFormatView(
            job.RequestFormatId, RequestMediaType.Audiobook, RequestFormatStatus.Requested,
            new RequestFormatProgressView(code, code));

        var described = ProviderCopyCards.Describe(job, format, isCurrentFile: true, live: null, isFileDiscarded: true);

        Assert.AreEqual("NotUsed", described.Stage);
        Assert.AreEqual(ProviderCopyAlternatives.Open, described.Alternatives);
    }

    [TestMethod]
    public void ADeliveredCopyStaysDeliveredAfterItsStagedFileIsCleanedUp()
    {
        var job = Completed();
        var format = new RequestFormatView(
            job.RequestFormatId, RequestMediaType.Audiobook, RequestFormatStatus.Available, null);

        var described = ProviderCopyCards.Describe(job, format, isCurrentFile: true, live: null, isFileDiscarded: true);

        Assert.AreEqual("Delivered", described.Stage);
    }

    [TestMethod]
    public void ALaterFilesProgressIsNotReportedAsThisCopys()
    {
        var described = Describe(Completed(), new RequestFormatProgressView("Publishing", "Publishing"), isCurrentFile: false);

        Assert.AreEqual("Received", described.Stage);
    }

    [TestMethod]
    public void EveryOpenCopyIsShownAndOtherwiseOnlyTheNewest()
    {
        var format = Guid.NewGuid();
        var older = Job(format, Now);
        older.Cancel("Ended.", Now);
        var newer = Job(format, Now.AddMinutes(1));
        newer.Cancel("Ended.", Now.AddMinutes(1));

        Assert.AreSame(newer, ProviderCopyCards.Select([older, newer]).Single());

        var open = Job(format, Now.AddMinutes(-1));
        var alsoOpen = Job(format, Now.AddMinutes(2));

        CollectionAssert.AreEqual(new[] { open, alsoOpen }, ProviderCopyCards.Select([older, newer, alsoOpen, open]).ToArray());
    }

    private static ProviderCopyStage Describe(
        ProviderAcquisitionJob job, RequestFormatProgressView? progress = null, bool isCurrentFile = false) =>
        ProviderCopyCards.Describe(
            job, new RequestFormatView(job.RequestFormatId, RequestMediaType.Ebook, RequestFormatStatus.Requested, progress),
            isCurrentFile, live: null);

    private static ProviderAcquisitionJob Job(Guid formatId, DateTimeOffset createdAtUtc) => new(
        Guid.NewGuid(), formatId, Guid.NewGuid(), "example-source", null, Guid.NewGuid().ToString("N"), "copy-1", null, null,
        createdAtUtc);

    private static ProviderAcquisitionJob Waiting(string interactionType)
    {
        var job = Job(Guid.NewGuid(), Now);
        job.RecordSubmission("job-1", ProviderAcquisitionJobLifecycleState.Waiting, null, Now);
        job.ApplyStatus(ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-approval", interactionType, null, null, null,
            null, null, null, null, null, null, Now);
        return job;
    }

    private static ProviderAcquisitionJob Completed()
    {
        var job = Job(Guid.NewGuid(), Now);
        job.RecordSubmission("job-1", ProviderAcquisitionJobLifecycleState.Running, null, Now);
        job.ApplyStatus(ProviderAcquisitionJobLifecycleState.Completed, null, null, null, null, null,
            null, null, null, null, null, null, Now);
        return job;
    }
}
