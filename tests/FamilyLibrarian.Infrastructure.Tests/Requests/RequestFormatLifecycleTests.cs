using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Requests;

/// <summary>
/// The format lifecycle matrix: one row per "current truth" in the agreed Needs attention table. These are pure
/// projections over stored facts; nothing here reads a provider.
/// </summary>
[TestClass]
public sealed class RequestFormatLifecycleTests
{
    private static readonly RequestFormatProgressView NoBase = null!;

    private static FormatLifecycleFacts Facts(
        RequestStatus request = RequestStatus.PendingAcquisition,
        RequestFormatStatus format = RequestFormatStatus.Requested,
        Guid? id = null,
        bool question = false,
        bool artifact = false,
        ProviderAcquisitionJobLifecycleState? job = null,
        string? phase = null,
        string? interaction = null,
        string? message = null,
        ProviderJobFormatHold hold = ProviderJobFormatHold.None,
        int review = 0,
        int supervised = 0,
        int blocked = 0,
        string[]? sources = null,
        string[]? reasons = null,
        bool withdrawing = false,
        bool unconfirmed = false,
        int attempts = 0,
        string? evidence = null) =>
        new(id ?? Guid.NewGuid(), request, format, question, artifact, job, phase, interaction, message, hold,
            review, review > 0 ? sources : null, supervised, blocked, supervised > 0 ? sources : null, reasons,
            withdrawing, unconfirmed, attempts, evidence);

    [TestMethod]
    public void OnlyBlockedCandidatesHaveReasonsButNothingToApprove()
    {
        var result = RequestFormatLifecycle.Project(
            RequestFormatProgress.AwaitingSource,
            Facts(blocked: 2, reasons: ["Over this source's allowance."]));

        Assert.AreEqual(RequestFormatLifecycle.PolicyBlocked, result.Code);
        Assert.AreEqual(RequestAttention.None, result.Attention);
        Assert.AreEqual(0, result.ActionableCandidateCount);
        Assert.AreEqual(2, result.BlockedCandidateCount);
        Assert.AreEqual("Over this source's allowance.", string.Join("|", result.BlockedReasons!));
        Assert.AreEqual("Blocked by source policy", result.Label);
    }

    [TestMethod]
    public void AnActionableCandidateNeedsApprovalAndIsCountedOnceHoweverManyCopies()
    {
        var facts = Facts(supervised: 3, blocked: 1, sources: ["Example source"]);
        var result = RequestFormatLifecycle.Project(RequestFormatProgress.AwaitingSource, facts);

        Assert.AreEqual(RequestFormatLifecycle.AwaitingApproval, result.Code);
        Assert.AreEqual(RequestAttention.Administrator, result.Attention);
        Assert.AreEqual(RequestAttentionReason.Approval, result.Reason);
        Assert.AreEqual(3, result.ActionableCandidateCount);
        Assert.AreEqual(1, result.BlockedCandidateCount);
        Assert.AreEqual("Example source", string.Join("|", result.SourceNames!));

        // The format is one item, not three, in the count.
        var counts = Count(result);
        Assert.AreEqual(1, counts.Total);
        Assert.AreEqual(1, counts.Approval);
    }

    [TestMethod]
    public void ReviewCandidatesAndSupervisedCopiesTogetherAreStillOneFormat()
    {
        var result = RequestFormatLifecycle.Project(
            null, Facts(request: RequestStatus.NeedsReview, review: 2, supervised: 0, sources: ["Source A"]) with
            {
                ActionableSupervisedCandidates = 1,
                SupervisedSources = ["Source B"]
            });

        Assert.AreEqual(3, result.ActionableCandidateCount);
        Assert.AreEqual("Source A|Source B", string.Join("|", result.SourceNames!));
        Assert.AreEqual(1, Count(result).Total);
    }

    [TestMethod]
    public void AnOfferWaitingForApprovalIsApprovalWorkWithoutAnyCandidateCount()
    {
        var result = RequestFormatLifecycle.Project(
            new RequestFormatProgressView("AwaitingProviderAction", "A librarian is working with the provider."),
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "approval"));

        Assert.AreEqual(RequestFormatLifecycle.AwaitingApproval, result.Code);
        Assert.AreEqual(RequestAttentionReason.Approval, result.Reason);
    }

    [TestMethod]
    public void AnApprovedCopyWaitingOnTheSourceRecordsTheApprovalWithoutAskingAgain()
    {
        var result = RequestFormatLifecycle.Project(
            new RequestFormatProgressView("AwaitingProviderAction", "A librarian is working with the provider."),
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "external-action",
                hold: ProviderJobFormatHold.Approved, supervised: 2, sources: ["Example source"]));

        Assert.AreEqual(RequestFormatLifecycle.ApprovedWaiting, result.Code);
        Assert.AreEqual(RequestAttention.None, result.Attention);
        Assert.AreEqual(0, result.ActionableCandidateCount, "Other copies are not offered while one is approved.");
        StringAssert.Contains(result.AdminText, "no further approval is needed");
        Assert.AreEqual(0, Count(result).Total);
    }

    [TestMethod]
    public void AnAutomaticConditionTheSourceExplainsIsShownWithoutAdministratorAttention()
    {
        var result = RequestFormatLifecycle.Project(
            null,
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "external-action",
                hold: ProviderJobFormatHold.Approved,
                message: "Waits until this copy no longer counts against the allowance."));

        Assert.AreEqual(RequestAttention.None, result.Attention);
        StringAssert.Contains(result.AdminText, "no longer counts against the allowance");
    }

    [TestMethod]
    [DataRow(ProviderJobApprovalHold.Automatic, RequestFormatLifecycle.ApprovedHeld, RequestAttention.None, 0)]
    [DataRow(ProviderJobApprovalHold.ActionNeeded, RequestFormatLifecycle.ApprovedHeldAction, RequestAttention.Administrator, 1)]
    public void AHeldApprovalAsksForAttentionOnlyWhenAPersonMustAct(
        ProviderJobApprovalHold approvalHold, string code, RequestAttention attention, int counted)
    {
        var result = RequestFormatLifecycle.Project(
            null,
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "external-action",
                hold: ProviderJobFormatHold.Approved) with { JobApprovalHold = approvalHold });

        Assert.AreEqual(code, result.Code);
        Assert.AreEqual(attention, result.Attention);
        Assert.AreEqual(counted, Count(result).ReadinessAction);
        Assert.AreEqual(counted, Count(result).Total);
        Assert.AreEqual(RequestFormatLifecycle.BeingArranged, RequestFormatLifecycle.ForRequester(NoBase, result)!.Code);
    }

    [TestMethod]
    public void ARemovedFileGivesWayToWhatHappensNext()
    {
        var removed = new RequestFormatProgressView(RequestFormatProgress.FileRemovedCode, "The received file was removed.");

        var result = RequestFormatLifecycle.Project(removed, Facts());

        Assert.AreEqual(RequestFormatLifecycle.AwaitingNextCheck, result.Code);
        Assert.AreEqual(
            RequestFormatLifecycle.AwaitingNextCheck, RequestFormatLifecycle.ForRequester(removed, result)!.Code);
    }

    [TestMethod]
    public void AnUnreportedHoldIsNeverInventedFromAMissingFact()
    {
        // A waiting job whose provider reported neither an interaction nor a hold says nothing a person can act on.
        var result = RequestFormatLifecycle.Project(
            new RequestFormatProgressView("AwaitingProviderAction", "A librarian is working with the provider."),
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting));

        Assert.AreEqual(RequestAttention.None, result.Attention);
        Assert.AreEqual(RequestAttentionReason.None, result.Reason);
    }

    [TestMethod]
    public void AProviderStepOnlyAPersonCanTakeNeedsTheSupportedAction()
    {
        var result = RequestFormatLifecycle.Project(
            new RequestFormatProgressView("AwaitingProviderAction", "A librarian is working with the provider."),
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "human-verification"));

        Assert.AreEqual(RequestAttention.Administrator, result.Attention);
        Assert.AreEqual(RequestAttentionReason.ReadinessAction, result.Reason);
        Assert.AreEqual("AwaitingProviderAction", result.Code);
        Assert.AreEqual(1, Count(result).ReadinessAction);
    }

    [TestMethod]
    public void APausedAcquisitionKeepsItsExistingNeedsTheLibrarianMeaning()
    {
        var paused = RequestFormatProgress.Describe(null, null, null, null, ProviderAcquisitionJobLifecycleState.Running, "paused-disk-space");
        var result = RequestFormatLifecycle.Project(
            paused, Facts(job: ProviderAcquisitionJobLifecycleState.Running, phase: "paused-disk-space"));

        Assert.AreEqual(RequestAttentionReason.ReadinessAction, result.Reason);
        Assert.AreEqual("AcquisitionPaused", result.Code);
    }

    [TestMethod]
    public void AnOrdinaryRunningDownloadNeedsNoOne()
    {
        var running = RequestFormatProgress.Describe(null, null, null, null, ProviderAcquisitionJobLifecycleState.Running, "downloading");
        var result = RequestFormatLifecycle.Project(
            running, Facts(job: ProviderAcquisitionJobLifecycleState.Running, phase: "downloading", supervised: 2));

        Assert.AreEqual(RequestAttention.None, result.Attention);
        Assert.AreEqual("AcquisitionInProgress", result.Code);
        Assert.AreEqual(0, result.ActionableCandidateCount, "A download in flight makes other copies stale.");
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued)]
    public void AnUncertainSubmissionIsReconciledWithNoCompetingAcquisitionOrAttention(
        ProviderAcquisitionJobLifecycleState state)
    {
        var result = RequestFormatLifecycle.Project(
            null,
            Facts(job: state, interaction: state == ProviderAcquisitionJobLifecycleState.Waiting ? "approval" : null,
                hold: ProviderJobFormatHold.Unconfirmed, supervised: 2, review: 1));

        Assert.AreEqual(RequestFormatLifecycle.PendingReconciliation, result.Code);
        Assert.AreEqual(RequestAttention.None, result.Attention);
        Assert.AreEqual(0, result.ActionableCandidateCount);
        StringAssert.Contains(result.AdminText, "cancelling cannot recall");
        Assert.DoesNotContain("cancelled", result.AdminText.Replace("cancelling", string.Empty), StringComparison.OrdinalIgnoreCase,
            "A withdrawal must never read as a successful cancellation while the outcome is unknown.");
    }

    [TestMethod]
    [DataRow(RequestStatus.Cancelled, RequestFormatStatus.Cancelled)]
    [DataRow(RequestStatus.NotAvailable, RequestFormatStatus.NotAvailable)]
    [DataRow(RequestStatus.Available, RequestFormatStatus.Available)]
    public void AWithdrawalAwaitingTheSourceOutlivesTheClosedRequestAsAQuietRetryableFact(
        RequestStatus request, RequestFormatStatus format)
    {
        var result = RequestFormatLifecycle.Project(
            null, Facts(request: request, format: format, job: ProviderAcquisitionJobLifecycleState.Running,
                withdrawing: true, attempts: 3));

        Assert.AreEqual(RequestFormatLifecycle.WithdrawalPending, result.Code);
        Assert.AreEqual(RequestAttention.None, result.Attention, "It retries by itself; it is never administrator work.");
        Assert.IsTrue(result.CanRetryWithdrawal);
        StringAssert.Contains(result.AdminText, "3 times");
        Assert.AreEqual("Withdrawal pending", result.Label);
    }

    [TestMethod]
    public void AWithdrawalWhoseAddIsInDoubtIsReconciledAndSaysItCannotBeRecalled()
    {
        var open = RequestFormatLifecycle.Project(
            null, Facts(job: ProviderAcquisitionJobLifecycleState.Running, hold: ProviderJobFormatHold.Unconfirmed,
                withdrawing: true, unconfirmed: true, supervised: 2));
        var closed = RequestFormatLifecycle.Project(
            null, Facts(request: RequestStatus.Cancelled, format: RequestFormatStatus.Cancelled,
                job: ProviderAcquisitionJobLifecycleState.Running, hold: ProviderJobFormatHold.Unconfirmed,
                withdrawing: true, unconfirmed: true));

        Assert.AreEqual(RequestFormatLifecycle.PendingReconciliation, open.Code, "Still an open request: the agreed code.");
        Assert.AreEqual(RequestFormatLifecycle.WithdrawalPending, closed.Code, "A closed request has no reconciliation story to tell a requester.");
        foreach (var result in new[] { open, closed })
        {
            Assert.AreEqual(RequestAttention.None, result.Attention);
            Assert.AreEqual(0, result.ActionableCandidateCount, "Nothing competing is offered while the add is in doubt.");
            StringAssert.Contains(result.AdminText, "cannot recall");
            Assert.IsTrue(result.CanRetryWithdrawal);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void APendingWithdrawalTellsTheAdministratorWhyAndHowToReconcile(bool held)
    {
        var result = RequestFormatLifecycle.Project(
            null, Facts(job: ProviderAcquisitionJobLifecycleState.Running, withdrawing: true, unconfirmed: held,
                attempts: 2, evidence: "The source could not be reached to confirm the cancellation."));

        StringAssert.Contains(result.AdminText, "The source could not be reached to confirm the cancellation.");
        StringAssert.Contains(result.AdminText, "retried automatically");
        StringAssert.Contains(result.AdminText, "Settings > Sources");
        Assert.AreEqual(held, result.AdminText.Contains("format is held", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ARequesterNeverLearnsOfAWithdrawalOrItsReconciliation()
    {
        var closed = RequestFormatLifecycle.Project(
            null, Facts(request: RequestStatus.Cancelled, format: RequestFormatStatus.Cancelled,
                job: ProviderAcquisitionJobLifecycleState.Running, withdrawing: true));
        var cancelledBase = new RequestFormatProgressView("Cancelled", "Cancelled.");

        var forRequester = RequestFormatLifecycle.ForRequester(cancelledBase, closed);

        Assert.AreSame(cancelledBase, forRequester, "The requester keeps what they were already shown.");
    }

    [TestMethod]
    public void WithoutAWithdrawalNothingIsRetryable()
    {
        var result = RequestFormatLifecycle.Project(
            null, Facts(job: ProviderAcquisitionJobLifecycleState.Running, hold: ProviderJobFormatHold.Unconfirmed));

        Assert.IsFalse(result.CanRetryWithdrawal, "An ordinary uncertain add is reconciled by the source, not retried by us.");
    }

    [TestMethod]
    public void APublishingFailureRecoversTheExistingArtifactWithoutANewAcquisition()
    {
        var failed = RequestFormatProgress.Describe(
            MediaAssetStorageState.Trusted, null, FamilyLibrarian.Domain.Publishing.LibraryImportStatus.Failed, null);
        var result = RequestFormatLifecycle.Project(failed, Facts(artifact: true, supervised: 2));

        Assert.AreEqual(RequestAttentionReason.PublishingFailure, result.Reason);
        Assert.AreEqual("PublishingNeedsAttention", result.Code);
        StringAssert.Contains(result.AdminText, "nothing new is downloaded");
        Assert.AreEqual(1, Count(result).PublishingFailure);
    }

    [TestMethod]
    public void AnUnmatchedReceivedFileIsAMatchReview()
    {
        var unmatched = RequestFormatProgress.Describe(MediaAssetStorageState.Unmatched, null, null, null);
        var result = RequestFormatLifecycle.Project(unmatched, Facts());

        Assert.AreEqual(RequestAttentionReason.MatchReview, result.Reason);
    }

    [TestMethod]
    public void OnlyTheOutstandingFormatContributesWhenTheOtherIsDelivered()
    {
        var ebook = Guid.NewGuid();
        var audiobook = Guid.NewGuid();
        var projected = RequestFormatLifecycle.ProjectRequest(
        [
            (new RequestFormatProgressView("Available", "Available in the family library."),
                Facts(format: RequestFormatStatus.Available, id: ebook, supervised: 1, sources: ["Example source"])),
            (null, Facts(id: audiobook, supervised: 1, sources: ["Example source"]))
        ]);

        Assert.AreEqual(RequestAttention.None, projected[ebook].Attention, "The delivered format has nothing outstanding.");
        Assert.AreEqual(RequestAttention.Administrator, projected[audiobook].Attention);
        Assert.AreEqual(1, Count(projected.Values.ToArray()).Total);
    }

    [TestMethod]
    public void AnotherSourceFulfillingTheFormatClearsStaleCandidateAttention()
    {
        // Same stored candidates before and after the other source's copy arrives.
        var before = RequestFormatLifecycle.Project(null, Facts(supervised: 2, review: 1));
        Assert.AreEqual(RequestAttention.Administrator, before.Attention);

        var delivered = RequestFormatLifecycle.Project(
            new RequestFormatProgressView("Available", "Available in the family library."),
            Facts(format: RequestFormatStatus.Available, supervised: 2, review: 1));
        Assert.AreEqual(RequestAttention.None, delivered.Attention);

        var received = RequestFormatLifecycle.Project(
            new RequestFormatProgressView("AwaitingSecurityScan", "File received — awaiting security scan."),
            Facts(artifact: true, supervised: 2, review: 1));
        Assert.AreEqual(RequestAttention.None, received.Attention);

        var closed = RequestFormatLifecycle.Project(null, Facts(request: RequestStatus.Cancelled, supervised: 2));
        Assert.AreEqual(RequestAttention.None, closed.Attention);
    }

    [TestMethod]
    public void ARequesterQuestionIsNotAdministratorWork()
    {
        var result = RequestFormatLifecycle.Project(
            RequestFormatProgress.QuestionOpen, Facts(request: RequestStatus.NeedsReview, question: true, review: 2));

        Assert.AreEqual(RequestAttention.Requester, result.Attention);
        Assert.AreEqual(0, Count(result).Total);
    }

    [TestMethod]
    public void ARequestPutIntoReviewWithNoFormatExplainingItIsAReviewOfEachFormatWaitingOnNothingElse()
    {
        var ebook = Guid.NewGuid();
        var audiobook = Guid.NewGuid();
        var projected = RequestFormatLifecycle.ProjectRequest(
        [
            (null, Facts(request: RequestStatus.NeedsReview, id: ebook)),
            (RequestFormatProgress.AwaitingSource, Facts(request: RequestStatus.NeedsReview, id: audiobook))
        ]);

        Assert.AreEqual(RequestAttentionReason.MatchReview, projected[ebook].Reason);
        Assert.AreEqual(RequestAttention.None, projected[audiobook].Attention, "A format still waiting for a source is routine waiting.");
    }

    [TestMethod]
    public void AReviewedRequestDoesNotFlagItsOtherFormatsWhenOneAlreadyExplainsIt()
    {
        var ebook = Guid.NewGuid();
        var audiobook = Guid.NewGuid();
        var projected = RequestFormatLifecycle.ProjectRequest(
        [
            (null, Facts(request: RequestStatus.NeedsReview, id: ebook, review: 1, sources: ["Example source"])),
            (null, Facts(request: RequestStatus.NeedsReview, id: audiobook))
        ]);

        Assert.AreEqual(RequestAttentionReason.Approval, projected[ebook].Reason);
        Assert.AreEqual(RequestAttention.None, projected[audiobook].Attention);
        Assert.AreEqual(1, Count(projected.Values.ToArray()).Total);
    }

    [TestMethod]
    public void RoutineWaitingNeverInflatesTheCount()
    {
        foreach (var progress in new[] { RequestFormatProgress.AwaitingSource, null })
        {
            var result = RequestFormatLifecycle.Project(progress, Facts());
            Assert.AreEqual(RequestAttention.None, result.Attention);
            Assert.AreEqual(0, Count(result).Total);
        }

        var retrying = RequestFormatProgress.Describe(
            null, null, null, null, ProviderAcquisitionJobLifecycleState.Failed, null, providerJobAdvancingToNextCandidate: true);
        Assert.AreEqual(RequestAttention.None, RequestFormatLifecycle.Project(
            retrying, Facts(job: ProviderAcquisitionJobLifecycleState.Failed)).Attention);
    }

    [TestMethod]
    public void AGenuineFailedAcquisitionNeedsTheLibrarianButOnlyWhenNothingElseIsOnOffer()
    {
        var failed = RequestFormatProgress.Describe(null, null, null, null, ProviderAcquisitionJobLifecycleState.Failed, null);
        Assert.AreEqual(
            RequestAttentionReason.ReadinessAction,
            RequestFormatLifecycle.Project(failed, Facts(job: ProviderAcquisitionJobLifecycleState.Failed)).Reason);
        Assert.AreEqual(
            RequestAttentionReason.Approval,
            RequestFormatLifecycle.Project(failed, Facts(job: ProviderAcquisitionJobLifecycleState.Failed, supervised: 1)).Reason);
    }

    [TestMethod]
    public void RequestersNeverLearnOfApprovalsHoldsReconciliationOrPolicy()
    {
        var offer = RequestFormatLifecycle.Project(null, Facts(supervised: 1, blocked: 1, reasons: ["Costs 1.2 GB of allowance."]));
        var held = RequestFormatLifecycle.Project(null,
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "external-action",
                hold: ProviderJobFormatHold.Approved, message: "Account ratio below 1.0."));
        var uncertain = RequestFormatLifecycle.Project(null,
            Facts(job: ProviderAcquisitionJobLifecycleState.Running, hold: ProviderJobFormatHold.Unconfirmed));
        var blockedOnly = RequestFormatLifecycle.Project(null, Facts(blocked: 1, reasons: ["Blocked by ratio."]));

        foreach (var view in new[] { offer, held, uncertain, blockedOnly })
        {
            var requester = RequestFormatLifecycle.ForRequester(NoBase, view);
            var text = requester is null ? string.Empty : requester.Code + requester.Description;
            foreach (var secret in new[] { "allowance", "ratio", "policy", "approv", "hold", "cost", "GB", "reconcil" })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase, $"requester text: {text}");
            }
        }

        Assert.AreEqual(RequestFormatLifecycle.LibrarianReviewing, RequestFormatLifecycle.ForRequester(NoBase, offer)!.Code);
        Assert.AreEqual(RequestFormatLifecycle.BeingArranged, RequestFormatLifecycle.ForRequester(NoBase, held)!.Code);
        Assert.AreEqual(RequestFormatLifecycle.BeingArranged, RequestFormatLifecycle.ForRequester(NoBase, uncertain)!.Code);
        Assert.IsNull(RequestFormatLifecycle.ForRequester(NoBase, blockedOnly), "Blocked-only copies leave the requester's existing wording.");
    }

    [TestMethod]
    public void AdministratorOnlyReasonsHaveShortChipLabels()
    {
        Assert.AreEqual("Needs approval", RequestFormatLifecycle.Project(null, Facts(supervised: 1)).Label);
        Assert.AreEqual("Approved, waiting", RequestFormatLifecycle.Project(null,
            Facts(job: ProviderAcquisitionJobLifecycleState.Waiting, interaction: "external-action")).Label);
        Assert.AreEqual("Confirming with source", RequestFormatLifecycle.Project(null,
            Facts(job: ProviderAcquisitionJobLifecycleState.Running, hold: ProviderJobFormatHold.Unconfirmed)).Label);
        Assert.AreEqual("Awaiting next check", RequestFormatLifecycle.Project(null, Facts()).Label);
    }

    private static FormatAttentionCounts Count(params FormatAttentionView[] views) =>
        FormatAttentionCounts.From(
        [
            new BookRequestView(
                Guid.NewGuid(), Guid.NewGuid(), "Title", [], null, RequestStatus.PendingAcquisition,
                views.Select(view => new RequestFormatView(
                    Guid.NewGuid(), RequestMediaType.Ebook, RequestFormatStatus.Requested, Attention: view)).ToArray(),
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0)
        ]);
}
