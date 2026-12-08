using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

/// <summary>Persistent approvals are asked for once, on the submission that creates the job, and repeated on its retries.</summary>
[TestClass]
public sealed class ProviderPersistentApprovalNegotiationEndpointTests
{
    [TestMethod]
    [DataRow("acquire-withdrawal,persistent-approval", "revision-1", true, true)]
    [DataRow("acquire-withdrawal,persistent-approval", null, true, false)]
    [DataRow("persistent-approval", "revision-1", false, false)]
    [DataRow("acquire-withdrawal", "revision-1", true, false)]
    [DataRow("other", "revision-1", false, false)]
    public async Task TheOptionsAreSavedWithTheIntentAndRepeatedAfterALostResponseWhateverTheSourceSaysByThen(
        string features, string? revision, bool withdrawal, bool persistent)
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Harness.Client.Script = search =>
            [WaitingRecheckClient.Identifier("accepted-copy", search) with { CandidateRevision = revision }];
        await DeclareAsync(scenario, features);
        scenario.Harness.Client.SubmitFailure = new TimeoutException("The response was lost.");

        await scenario.Harness.RecheckAsync();

        var saved = await scenario.JobAsync();
        Assert.IsNull(saved.ProviderJobId);
        Assert.AreEqual(withdrawal, saved.AcquireWithdrawalOptIn);
        Assert.AreEqual(persistent, saved.PersistentApprovalOptIn);

        // The source is upgraded, or rolled back, before the retry.
        await DeclareAsync(scenario, withdrawal ? "other" : "acquire-withdrawal,persistent-approval");
        scenario.Harness.Client.SubmitFailure = null;
        await scenario.MakeJobsDueAsync();
        await scenario.Harness.PollAsync();

        Assert.AreEqual(2, scenario.Harness.Client.Submissions.Count);
        Assert.AreEqual(1, scenario.Harness.Client.SubmittedKeys.Distinct().Count());
        foreach (var sent in scenario.Harness.Client.Submissions)
        {
            Assert.AreEqual(withdrawal, sent.AcquireWithdrawal);
            Assert.AreEqual(persistent, sent.PersistentApproval);
            Assert.AreEqual(revision, sent.CandidateRevision);
        }

        Assert.AreEqual(persistent, (await scenario.JobAsync()).PersistentApprovalOptIn);
    }

    private static Task<int> DeclareAsync(PolicyRefusalScenario scenario, string features) =>
        scenario.Harness.ReadAsync(async database =>
        {
            var provider = await database.ExternalProviders.SingleAsync();
            provider.RecordTestResult(
                true, null, "2", "features:" + features, null, DateTimeOffset.UtcNow, instanceId: "instance-a", manifestReached: true);
            await database.SaveChangesAsync();
            return 0;
        });
}

/// <summary>What the card offers, accepts and records for an approval that has no expiry.</summary>
[TestClass]
public sealed class ProviderPersistentApprovalCardEndpointTests
{
    private const string Headroom = "ack-account-headroom";
    private const string HoldText = "Confirm that this account can accept one more download.";
    private const long Ceiling = 5_000_000;

    private static readonly DateTimeOffset Approved = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static readonly ProviderApprovalAction Counted = new(
        "allow-cost", "Download when allowed, even if it counts", true,
        new ProviderCost(ProviderCostState.Unknown, "May count up to 5000000 bytes."), [],
        "I accept that up to 5000000 bytes may count.", Ceiling);

    private static readonly ProviderApprovalAction Confirm = new(
        Headroom, "Confirm account capacity", false, null, [], HoldText, Acknowledges: "account-headroom");

    [TestMethod]
    public async Task TheAccountConfirmationIsItsOwnStepAndLeavesTheApprovalAndItsTermsAsTheyWere()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        HoldForConfirmation(scenario);

        var held = (await scenario.GetAsync()).Copies!.Single();
        Assert.AreEqual("ApprovedHeldAction", held.Stage);
        Assert.AreEqual(HoldText, held.HoldMessage);
        Assert.AreEqual(Approved, held.HoldSinceUtc);
        Assert.AreEqual("AcknowledgeToStart", held.Alternatives);
        Assert.IsTrue(held.CanCancel);
        await scenario.PollAsync();
        Assert.AreEqual(ProviderJobApprovalHold.ActionNeeded, (await scenario.ReloadJobAsync()).ApprovalHold);

        var offered = (await scenario.GetAsync()).Approvals.Single();
        Assert.IsTrue(offered.Actions.Single().ConfirmsHold, "An ordinary choice would replace the approval's terms.");
        var replacing = await scenario.ApproveAsync("offer-2", "allow-cost", acknowledged: true);
        Assert.AreEqual("ActionNotOffered", replacing.Body!.Outcome);
        var unticked = await scenario.ApproveAsync("offer-2", Headroom, acknowledged: false);
        Assert.AreEqual("AcknowledgementRequired", unticked.Body!.Outcome);
        Assert.IsEmpty(scenario.Client.Approvals);

        // The source applies the confirmation, but its answer is lost.
        scenario.Client.ApproveFailure = new TimeoutException("Lost.");
        var lost = await scenario.ApproveAsync("offer-2", Headroom, acknowledged: true);
        Assert.AreEqual("Unknown", lost.Body!.Outcome);
        StringAssert.Contains(lost.Body.Message, "unchanged");
        var unsettled = await scenario.ReloadJobAsync();
        Assert.IsTrue(unsettled.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.AreEqual(Headroom, scenario.Client.Approvals.Single().ActionId);

        scenario.Client.ApproveFailure = null;
        scenario.Client.StatusOverride = id => Grant(id, hold: null);
        await scenario.PollAsync();

        var after = await scenario.GetAsync();
        var grant = after.Approvals.Single().Authorization!;
        Assert.AreEqual("allow-cost", grant.ActionId);
        Assert.AreEqual("Persistent", grant.Profile);
        Assert.AreEqual(Ceiling, grant.MaxCostBytes);
        Assert.AreEqual(Approved, grant.ApprovedAtUtc);
        Assert.IsNull(grant.ExpiresAtUtc);
        Assert.AreEqual("ApprovedWaiting", after.Copies!.Single().Stage);
        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderJobApprovalHold.None, job.ApprovalHold);
        Assert.IsTrue(job.HoldsFormat(DateTimeOffset.UtcNow.AddYears(1)), "It has no expiry to run out.");
        var audit = (await scenario.AuditAsync(AuditActions.ProviderApprovalRequested)).Single();
        StringAssert.Contains(audit.Detail, "account-headroom");
    }

    [TestMethod]
    public async Task ACountedChoiceWithNoStatedCeilingIsNeitherOfferedNorAccepted()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.StatusOverride = id => ApprovalScenario.Offering(
            id, "offer-1", null, [ApprovalScenario.Free, Counted with { MaxCostBytes = null }]) with
        {
            Authorization = new ProviderAuthorization(ProviderAuthorizationState.None, Profile: ProviderApprovalProfile.Persistent)
        };

        var shown = (await scenario.GetAsync()).Approvals.Single();
        Assert.AreEqual("when-free", shown.Actions.Single().Id);
        Assert.IsNotNull(shown.WithheldReason);

        var forced = await scenario.ApproveAsync("offer-1", "allow-cost", acknowledged: true);
        Assert.AreEqual("ActionNotOffered", forced.Body!.Outcome);
        Assert.IsEmpty(scenario.Client.Approvals);
    }

    [TestMethod]
    public async Task ACheckThatReadNothingMovesLastCheckedAndLeavesTheCostReadingWhereItWas()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var read = new ProviderJobEvent(
            "check-1", Approved.AddMinutes(1), "checked",
            ObservedCost: new ProviderCost(ProviderCostState.Incurred, "Counted in full.", Ceiling, Approved));
        var failed = new ProviderJobEvent("check-2", Approved.AddMinutes(10), "checked", Message: "Could not be read.");
        scenario.Client.StatusOverride = id => Grant(id, hold: null) with { Events = [read] };
        await scenario.PollAsync();
        // The newest check has not been recorded by a poll yet: the status just read still counts.
        scenario.Client.StatusOverride = id => Grant(id, hold: null) with { Events = [read, failed] };

        var copy = (await scenario.GetAsync()).Copies!.Single();

        Assert.AreEqual(failed.AtUtc, copy.LastCheckedAtUtc);
        Assert.AreEqual("Counted in full.", copy.ObservedCost);
        Assert.AreEqual(Approved, copy.ObservedCostAtUtc, "The time the source read it, not the time of the event.");
        Assert.IsNull(copy.NextCheckAtUtc, "None was reported.");

        await scenario.PollAsync();
        scenario.Client.StatusOverride = id => Grant(id, hold: null);
        var recorded = (await scenario.GetAsync()).Copies!.Single();
        Assert.AreEqual(failed.AtUtc, recorded.LastCheckedAtUtc);
        Assert.AreEqual(Approved, recorded.ObservedCostAtUtc);
    }

    [TestMethod]
    public async Task AnUnreachableSourceStillShowsTheHoldThatNeedsAnAction()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        HoldForConfirmation(scenario);
        await scenario.PollAsync();

        scenario.Client.StatusOverride = _ => throw new HttpRequestException("Unreachable.");
        var response = await scenario.GetAsync();

        var copy = response.Copies!.Single();
        Assert.AreEqual("ApprovedHeldAction", copy.Stage);
        Assert.IsNull(copy.HoldMessage, "The source's words are not remembered as current.");
        Assert.IsTrue(response.Approvals.Single().Unreachable);
    }

    private static void HoldForConfirmation(ApprovalScenario scenario) => scenario.Client.StatusOverride = id => Grant(
        id, new ProviderAuthorizationHold("account-headroom", HoldText, false, Approved)) with
    {
        Interaction = new ProviderInteraction(
            "external-action", HoldText, null, true, null,
            new ProviderApprovalOffer("offer-2", [Confirm, Counted], "I confirm the account capacity stated below."),
            null, null, new ProviderCheckOffer(false))
    };

    private static ExternalProviderJobStatus Grant(string jobId, ProviderAuthorizationHold? hold) => new(
        jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
        new ProviderInteraction("external-action", "Approved.", null, true, null),
        null, null, 60,
        new ProviderAuthorization(
            ProviderAuthorizationState.Active, "allow-cost", true, Approved, null,
            ProviderApprovalProfile.Persistent, Ceiling, hold),
        []);
}
