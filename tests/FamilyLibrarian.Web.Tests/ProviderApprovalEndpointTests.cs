using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

// An administrator approving a provider's copy, against a simulated source with a real database. The words and the
// choices are the source's own; these tests use neutral ones, because nothing here may depend on what they mean.

/// <summary>Who may see and approve, what is sent, and what is recorded.</summary>
[TestClass]
public sealed class ProviderApprovalEndpointTests
{
    private static readonly string[] ActionIds = ["when-free", "allow-cost"];
    private static readonly string[] CountedWarnings = ["Account limits are not checked by this software."];

    [TestMethod]
    public async Task AnAdministratorSeesTheSourcesOfferAsItIsAndNobodyElseCan()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free, ApprovalScenario.Counted);

        var shown = (await scenario.GetAsync()).Approvals.Single();

        Assert.AreEqual("offer-1", shown.OfferId);
        Assert.IsTrue(shown.CanApprove);
        CollectionAssert.AreEqual(ActionIds, shown.Actions.Select(action => action.Id).ToArray());
        Assert.AreEqual("Approve when eligible", shown.Actions[0].Label);
        Assert.IsFalse(shown.Actions[0].AllowsCost);
        Assert.IsTrue(shown.Actions[1].AllowsCost);
        Assert.AreEqual("Incurred", shown.Actions[1].CostState);
        Assert.AreEqual("Counts up to 1.2 GB.", shown.Actions[1].CostSummary);
        CollectionAssert.AreEqual(CountedWarnings, shown.Actions[1].Warnings.ToArray());
        Assert.AreEqual(ApprovalScenario.CountedStatement, shown.Actions[1].Acknowledgement);

        using var member = scenario.Harness.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var path = $"/api/v1/admin/requests/{scenario.Request.Id}/approvals";
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await member.GetAsync(path)).StatusCode);
        (await member.PostAsJsonAsync("/api/auth/login", new LoginRequest
            { Email = WebTestFixture.UserEmail, Password = WebTestFixture.UserPassword })).EnsureSuccessStatusCode();
        member.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(member));
        Assert.AreEqual(HttpStatusCode.Forbidden, (await member.GetAsync(path)).StatusCode);
        var approve = $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/approve";
        Assert.AreEqual(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync(approve, new ApproveProviderCopyRequest("offer-1", "when-free", true, false))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/check", null)).StatusCode);
        Assert.IsEmpty(scenario.Client.Approvals);
    }

    [TestMethod]
    public async Task AnAdministratorsSessionAloneIsNotEnoughToApproveOrCheck()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        scenario.Check = new ProviderCheckOffer(true);
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        // Signed in as the administrator, but without the anti-forgery token a page of this site carries.
        using var forged = scenario.Harness.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await forged.PostAsJsonAsync("/api/auth/login", new LoginRequest
            { Email = FamilyLibrarianAppFactory.AdminEmail, Password = FamilyLibrarianAppFactory.AdminPassword })).EnsureSuccessStatusCode();

        var approve = await forged.PostAsJsonAsync(
            $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/approve",
            new ApproveProviderCopyRequest("offer-1", "when-free", true, false));
        var check = await forged.PostAsync($"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/check", null);

        Assert.AreEqual(HttpStatusCode.BadRequest, approve.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, check.StatusCode);
        Assert.IsEmpty(scenario.Client.Approvals);
        Assert.AreEqual(0, scenario.Client.CheckCalls);
    }

    [TestMethod]
    public async Task ApprovingSendsExactlyTheChoiceHoldsTheFormatAndRecordsWhatWasShown()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free, ApprovalScenario.Counted);

        var result = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual(HttpStatusCode.OK, result.Status);
        Assert.AreEqual("Applied", result.Body!.Outcome);
        CollectionAssert.AreEqual(
            new[] { new ProviderApprovalRequest("offer-1", "when-free", true, false) }, scenario.Client.Approvals);
        Assert.AreEqual(ProviderJobFormatHold.Approved, (await scenario.ReloadJobAsync()).FormatHold);
        // What the administrator was shown is on the record, with who chose it.
        var requested = await scenario.AuditAsync(AuditActions.ProviderApprovalRequested);
        Assert.HasCount(1, requested);
        StringAssert.Contains(requested[0].Detail, "when-free");
        StringAssert.Contains(requested[0].Detail, "Waits until nothing is counted.");
        Assert.IsNotNull(requested[0].ActorUserId);
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalApplied));

        // The format is held: nothing else starts, however good.
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy");

        // The source's record is kept once each, however often it is read.
        await scenario.PollAsync();
        await scenario.PollAsync();
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderJobEvents.CountAsync()));
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderJobEventRecorded));
        var history = (await scenario.GetAsync()).History.Single();
        Assert.AreEqual("approved", history.Type);
        Assert.AreEqual("when-free", history.ActionId);
    }

    [TestMethod]
    public async Task AChoiceThatAllowsCostNeedsItsOwnStatementAcceptedAndThatIsRecorded()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free, ApprovalScenario.Counted);

        var unticked = await scenario.ApproveAsync("offer-1", "allow-cost", acknowledged: false);
        var unconfirmed = await scenario.ApproveAsync("offer-1", "allow-cost", acknowledged: true, confirmed: false);

        Assert.AreEqual(HttpStatusCode.BadRequest, unticked.Status);
        Assert.AreEqual("AcknowledgementRequired", unticked.Body!.Outcome);
        Assert.AreEqual(HttpStatusCode.BadRequest, unconfirmed.Status);
        Assert.AreEqual("ConfirmationRequired", unconfirmed.Body!.Outcome);
        Assert.IsEmpty(scenario.Client.Approvals, "Nothing reaches the source without both.");
        Assert.AreEqual(ProviderJobFormatHold.None, (await scenario.ReloadJobAsync()).FormatHold);

        var accepted = await scenario.ApproveAsync("offer-1", "allow-cost", acknowledged: true);

        Assert.AreEqual("Applied", accepted.Body!.Outcome);
        Assert.AreEqual(new ProviderApprovalRequest("offer-1", "allow-cost", true, true), scenario.Client.Approvals.Single());
        var requested = (await scenario.AuditAsync(AuditActions.ProviderApprovalRequested)).Single();
        StringAssert.Contains(requested.Detail, "Counts up to 1.2 GB.");
        StringAssert.Contains(requested.Detail, "Account limits are not checked by this software.");
        StringAssert.Contains(requested.Detail, ApprovalScenario.CountedStatement);
        StringAssert.Contains(requested.Detail, "\"Acknowledged\": true");
        StringAssert.Contains(requested.Detail, "\"AllowsCost\": true");
    }

    [TestMethod]
    public async Task AChoiceMadeAgainstAnOldOfferOrANonexistentActionIsNotSent()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-2", ApprovalScenario.Free);

        var stale = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        var missing = await scenario.ApproveAsync("offer-2", "something-else", acknowledged: false);

        Assert.AreEqual(HttpStatusCode.Conflict, stale.Status);
        Assert.AreEqual("OfferChanged", stale.Body!.Outcome);
        Assert.AreEqual("offer-2", stale.Body.Approval!.OfferId, "The current offer comes back to be reviewed.");
        Assert.AreEqual("ActionNotOffered", missing.Body!.Outcome);
        Assert.IsEmpty(scenario.Client.Approvals);
    }

    [TestMethod]
    public async Task ASourceThatRefusesLeavesTheFormatAsItWasAndSaysSo()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.OnApprove = _ => new ProviderApprovalResult(
            ProviderApprovalResultKind.Refused, Code: "ACTION_NOT_ALLOWED", Message: "That is not allowed now.");

        var refused = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual(HttpStatusCode.Conflict, refused.Status);
        Assert.AreEqual("Refused", refused.Body!.Outcome);
        Assert.AreEqual("That is not allowed now.", refused.Body.Message);
        Assert.AreEqual("ACTION_NOT_ALLOWED", refused.Body.Code);
        Assert.AreEqual(ProviderJobFormatHold.None, (await scenario.ReloadJobAsync()).FormatHold, "Nothing is held.");
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalRefused));
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.Contains(scenario.Client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    public async Task AnOfferIsShownWithoutAnyInterpretationOfItsWordsOrItsCostStates()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        var odd = new ProviderApprovalAction("x:1", "Do the <b>other</b> thing", true, new ProviderCost(ProviderCostState.Unknown), [], null);
        var plain = new ProviderApprovalAction("x:2", "Plain", false, new ProviderCost(ProviderCostState.None, "No cost."), [], null);
        var uncosted = new ProviderApprovalAction("x:3", "Nothing said", false, null, [], null);
        await scenario.OfferAsync("offer-1", odd, plain, uncosted);

        var actions = (await scenario.GetAsync()).Approvals.Single().Actions;

        Assert.AreEqual("Do the <b>other</b> thing", actions[0].Label, "Sent as text, never as markup.");
        Assert.AreEqual("Unknown", actions[0].CostState, "An unreadable cost is never free.");
        Assert.IsTrue(actions[0].AllowsCost);
        Assert.AreEqual("None", actions[1].CostState);
        Assert.IsNull(actions[2].CostState);
        Assert.IsFalse(actions[2].AllowsCost);
    }

    [TestMethod]
    public async Task TheSourcesOwnPageIsNeverSentToTheBrowser()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        scenario.Link = new ProviderActionLink(new Uri("https://source.example.test/items/abc"), "Open the item page");
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);

        using var response = await scenario.Harness.Admin.GetAsync($"/api/v1/admin/requests/{scenario.Request.Id}/approvals");
        var body = await response.Content.ReadAsStringAsync();

        StringAssert.Contains(body, "offer-1");
        Assert.IsFalse(body.Contains("source.example.test", StringComparison.OrdinalIgnoreCase), body);
        Assert.IsFalse(body.Contains("Open the item page", StringComparison.Ordinal), body);
    }

    [TestMethod]
    public async Task NothingInTheApplicationApprovesOrChecksByItself()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free, ApprovalScenario.Counted);
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];

        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        await scenario.PollAsync();
        await SupervisedSetup.PassAsync(scenario.Harness);
        await scenario.Hold.BuiltInPassAsync();
        await scenario.Hold.AcceptBySavedPreferencesAsync();
        await scenario.GetAsync();

        Assert.IsEmpty(scenario.Client.Approvals);
        Assert.AreEqual(0, scenario.Client.CheckCalls);
    }
}

/// <summary>Approval is refused, before the source is asked, while something else owns the format.</summary>
[TestClass]
public sealed class ProviderApprovalPreconditionEndpointTests
{
    [TestMethod]
    [DataRow("queue-paused")]
    [DataRow("another-download-running")]
    [DataRow("another-copy-approved")]
    [DataRow("copy-already-received")]
    [DataRow("copy-held-for-a-decision")]
    [DataRow("format-busy")]
    public async Task ApprovalIsRefusedAndTheSourceIsNotAsked(string why)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        IDisposable? lease = null;
        switch (why)
        {
            case "queue-paused":
                await SetControlAsync(scenario.Harness.Admin, "process-queue", false);
                break;
            case "another-download-running":
                await scenario.OtherJobAsync("copy-b", running: true);
                break;
            case "another-copy-approved":
                await scenario.OtherJobAsync("copy-b", running: false);
                await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs
                    .Where(job => job.CandidateReference == "copy-b")
                    .ExecuteUpdateAsync(set => set.SetProperty(job => job.FormatHold, ProviderJobFormatHold.Approved)));
                break;
            case "copy-already-received":
                await scenario.ReceiveACopyAsync();
                break;
            case "copy-held-for-a-decision":
                await scenario.ReceiveACopyAsync(heldForADecision: true);
                break;
            default:
                await using (var scope = scenario.Harness.Factory.Services.CreateAsyncScope())
                {
                    lease = await scope.ServiceProvider.GetRequiredService<AcquisitionWorkflowGate>()
                        .TryStartAsync(scenario.Request.Formats.Single().FormatId, CancellationToken.None);
                }

                break;
        }

        using (lease)
        {
            var shown = (await scenario.GetAsync()).Approvals.Single(view => view.JobId == scenario.Job.Id);
            Assert.IsFalse(shown.CanApprove, "The page is told, so it can say why.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(shown.CannotApproveReason));

            var refused = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

            Assert.AreEqual(HttpStatusCode.Conflict, refused.Status);
            Assert.AreEqual("Blocked", refused.Body!.Outcome);
            Assert.AreEqual(shown.CannotApproveReason, refused.Body.Message);
            Assert.IsEmpty(scenario.Client.Approvals);
            Assert.AreEqual(ProviderJobFormatHold.None, (await scenario.ReloadJobAsync()).FormatHold);
        }
    }
}

/// <summary>What happens when the source's answer never comes, and when two things happen at once.</summary>
[TestClass]
public sealed class ProviderApprovalOutcomeEndpointTests
{
    private static readonly string[] SourceWarnings = ["A warning."];

    [TestMethod]
    [DataRow(false, DisplayName = "the source later says nothing was approved")]
    [DataRow(true, DisplayName = "the source later says it was approved")]
    public async Task AnApprovalWithNoAnswerHoldsTheFormatUntilALaterStatusSettlesIt(bool wasApplied)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.ApproveFailure = new HttpRequestException("The connection was lost.");

        var unknown = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual(HttpStatusCode.OK, unknown.Status);
        Assert.AreEqual("Unknown", unknown.Body!.Outcome);
        StringAssert.Contains(unknown.Body.Message, "may have been applied");
        var held = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, held.FormatHold);
        Assert.IsTrue(held.NextPollAtUtc <= DateTimeOffset.UtcNow.AddSeconds(30), "The source is asked again soon, not at its usual pace.");
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalOutcomeUnknown));
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy", "Assumed applied meanwhile.");

        scenario.Client.StatusOverride = id => wasApplied
            ? ApprovalScenario.Approved(id)
            : ApprovalScenario.Offering(id, "offer-1", scenario.Link, [ApprovalScenario.Free]);
        await scenario.PollAsync();

        Assert.AreEqual(wasApplied ? ProviderJobFormatHold.Approved : ProviderJobFormatHold.None,
            (await scenario.ReloadJobAsync()).FormatHold);
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        Assert.AreEqual(!wasApplied, scenario.Client.SubmittedCandidates.Contains("normal-copy"));
    }

    [TestMethod]
    public async Task APostRepeatedWhileTheFirstIsInFlightSendsOneApproval()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.DuringApprove = () => Task.Delay(400);

        var results = await Task.WhenAll(
            scenario.ApproveAsync("offer-1", "when-free", acknowledged: false),
            scenario.ApproveAsync("offer-1", "when-free", acknowledged: false));

        Assert.AreEqual(1, scenario.Client.Approvals.Count, "The second click never reaches the source.");
        Assert.AreEqual(1, results.Count(result => result.Body!.Outcome == "Applied"));
        Assert.AreEqual(1, results.Count(result => result.Status == HttpStatusCode.Conflict));
    }

    [TestMethod]
    public async Task ADownloadThatStartsWhileAnApprovalIsBeingSentIsDeferred()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.DuringApprove = async () =>
        {
            scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
            await scenario.Harness.MakeEverythingDueAsync();
            await scenario.Harness.RecheckAsync();
        };

        var result = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual("Applied", result.Body!.Outcome);
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy", "The hold was in place first.");
    }

    [TestMethod]
    public async Task AStatusReadWhileAnApprovalIsBeingSentCannotReleaseItsHold()
    {
        // The background poll reads the source's status as it stood before the approval landed. Applied at once, that
        // status (no authorization) would clear the hold set for the call, and a normal download could start meanwhile.
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var holdDuring = ProviderJobFormatHold.None;
        Task? poll = null;
        // Due before the approval starts, so the poll has reason to run while it is in flight.
        await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.ExecuteUpdateAsync(
            set => set.SetProperty(job => job.NextPollAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1))));
        scenario.Client.DuringApprove = async () =>
        {
            poll = scenario.Harness.PollAsync();
            await Task.Delay(500);
            holdDuring = (await scenario.ReloadJobAsync()).FormatHold;
            scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
            await scenario.Harness.MakeEverythingDueAsync();
            await scenario.Harness.RecheckAsync();
        };

        var result = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        await poll!;

        Assert.AreEqual("Applied", result.Body!.Outcome);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, holdDuring, "The hold stays while the call is in flight.");
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy");
        Assert.AreEqual(ProviderJobFormatHold.Approved, (await scenario.ReloadJobAsync()).FormatHold);
    }

    [TestMethod]
    public async Task AnApprovalTheSourceActsOnAtOnceMovesTheJobStraightToRunningAndHoldsNothing()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var providerJobId = scenario.Job.ProviderJobId!;
        ExternalProviderJobStatus Handed(string id) => new(
            id, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 60,
            new ProviderAuthorization(ProviderAuthorizationState.Submitted, "when-free", false, DateTimeOffset.UtcNow),
            [new ProviderJobEvent("submitted-1", DateTimeOffset.UtcNow, "submitted", ActionId: "when-free")]);
        scenario.Client.OnApprove = _ =>
        {
            scenario.Client.StatusOverride = Handed;
            return new ProviderApprovalResult(ProviderApprovalResultKind.Applied, Handed(providerJobId));
        };

        var result = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual("Applied", result.Body!.Outcome);
        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, job.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.None, job.FormatHold, "A running download needs no hold: it already counts as one.");
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderJobEvents.CountAsync()));
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    public async Task CancellingAnApprovedCopyWaitsForSourceEvidenceThenReleasesTheFormatAndRulesNothingOut()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        using var response = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/cancel", null);
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await scenario.ReloadJobAsync()).WithdrawalState);
        Assert.IsEmpty(scenario.Client.CancelRequests);

        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null);
        await scenario.PollAsync();
        var pending = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, pending.WithdrawalState);
        Assert.IsTrue(pending.HoldsFormat(DateTimeOffset.UtcNow));
        CollectionAssert.Contains(scenario.Client.CancelRequests, pending.ProviderJobId);

        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended));
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual(RequestStatus.PendingAcquisition, (await scenario.Harness.ReadAsync(database =>
            database.BookRequests.Where(request => request.Id == scenario.Request.Id).Select(request => request.Status).SingleAsync())));
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.AreEqual(0, await scenario.Harness.ReadAsync(database => database.DeclinedRequestCandidates.CountAsync()));
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.Contains(scenario.Client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    public async Task ACancelSentWhileAnApprovalIsInFlightWaitsForItAndThenWithdrawsIt()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        Task<HttpResponseMessage>? cancel = null;
        var stateDuring = ProviderAcquisitionJobLifecycleState.Waiting;
        scenario.Client.DuringApprove = async () =>
        {
            cancel = scenario.Harness.Admin.PostAsync(
                $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/cancel", null);
            await Task.Delay(500);
            stateDuring = (await scenario.ReloadJobAsync()).LifecycleState;
        };

        var approved = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        Assert.AreEqual(HttpStatusCode.Accepted, (await cancel!).StatusCode);

        Assert.AreEqual("Applied", approved.Body!.Outcome);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, stateDuring, "The withdrawal waited its turn.");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await scenario.ReloadJobAsync()).WithdrawalState);
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, null,
            new ProviderAuthorization(ProviderAuthorizationState.Submitted));
        await scenario.PollAsync();
        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsTrue(job.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.IsEmpty(scenario.Client.DeletedJobs);
        Assert.AreEqual(1, scenario.Client.Approvals.Count);

        await scenario.PollAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, (await scenario.ReloadJobAsync()).LifecycleState);
    }

    [TestMethod]
    public async Task AnApprovalThatExpiresAtTheSourceRulesNothingOutAndReleasesTheFormat()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("APPROVAL_EXPIRED", "The approval ran out.", false, null, null), null);
        await scenario.PollAsync();

        Assert.AreEqual(0, await scenario.Harness.ReadAsync(database => database.DeclinedRequestCandidates.CountAsync()),
            "Expiry says nothing against the copy.");
        Assert.IsFalse((await scenario.ReloadJobAsync()).HoldsFormat(DateTimeOffset.UtcNow));
        scenario.Client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.Contains(scenario.Client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    public async Task ApprovalsMadeAtTheSourceItselfAreRecordedOnceWithWhatItReports()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var at = DateTimeOffset.UtcNow.AddMinutes(-3);
        var events = new[]
        {
            new ProviderJobEvent("evt-1", at, "approved", "source-interface", "allow-cost", true, true,
                new ProviderCost(ProviderCostState.Incurred, "Counts up to 1.2 GB.")) { Warnings = ["A warning."] },
            new ProviderJobEvent("evt-2", at.AddMinutes(1), "checked", null, null, null, null, null,
                new ProviderCost(ProviderCostState.None, "Nothing counted."), "Read again.")
        };
        scenario.Client.StatusOverride = id => ApprovalScenario.Approved(id) with { Events = events };

        await scenario.PollAsync();
        await scenario.PollAsync();

        var history = (await scenario.GetAsync()).History;
        Assert.HasCount(2, history);
        Assert.AreEqual("source-interface", history[0].Origin);
        Assert.AreEqual("allow-cost", history[0].ActionId);
        Assert.AreEqual(true, history[0].AllowsCost);
        Assert.AreEqual("Counts up to 1.2 GB.", history[0].ShownCost);
        CollectionAssert.AreEqual(SourceWarnings, history[0].Warnings.ToArray());
        Assert.AreEqual("Nothing counted.", history[1].ObservedCost);
        Assert.AreEqual(2, (await scenario.AuditAsync(AuditActions.ProviderJobEventRecorded)).Count, "Once each in the audit log too.");
    }
}

/// <summary>Asking the source to check again.</summary>
[TestClass]
public sealed class ProviderApprovalCheckEndpointTests
{
    [TestMethod]
    public async Task ACheckIsAskedOnlyWhenTheSourceOffersOneAndItsAnswersAreShown()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);

        var notOffered = await scenario.CheckAsync();
        Assert.AreEqual(HttpStatusCode.Conflict, notOffered.Status);
        Assert.AreEqual(0, scenario.Client.CheckCalls);

        scenario.Check = new ProviderCheckOffer(true, null, 3);
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var checkedNow = await scenario.CheckAsync();
        Assert.AreEqual(HttpStatusCode.OK, checkedNow.Status);
        Assert.AreEqual(1, scenario.Client.CheckCalls);
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderCheckRequested));

        scenario.Client.OnCheck = () => new ProviderApprovalResult(
            ProviderApprovalResultKind.Throttled, Code: "TOO_SOON", Message: "Not yet.", RetryAfterSeconds: 90);
        var throttled = await scenario.CheckAsync();
        Assert.AreEqual(HttpStatusCode.TooManyRequests, throttled.Status);
        Assert.AreEqual(90, throttled.Body!.RetryAfterSeconds);
        Assert.AreEqual("Not yet.", throttled.Body.Message);
    }
}

/// <summary>One request with a simulated source that is waiting on an approval.</summary>
internal sealed class ApprovalScenario : IAsyncDisposable
{
    public const string CountedStatement = "I accept that up to 1.2 GB may count against my allowance.";

    public static readonly ProviderApprovalAction Free = new(
        "when-free", "Approve when eligible", false,
        new ProviderCost(ProviderCostState.Incurred, "Waits until nothing is counted."), [], null);

    public static readonly ProviderApprovalAction Counted = new(
        "allow-cost", "Download now and count it", true,
        new ProviderCost(ProviderCostState.Incurred, "Counts up to 1.2 GB.", 1_288_490_188),
        ["Account limits are not checked by this software."], CountedStatement);

    private ProviderAcquisitionJob? _job;

    private ApprovalScenario(HoldScenario hold) => Hold = hold;

    /// <summary>The candidate the waiting job is for.</summary>
    public string Reference { get; set; } = "approved-copy";

    /// <summary>What the supervised search says about where its copy comes from.</summary>
    public string? SourceSummary { get; set; }

    public HoldScenario Hold { get; }

    public WaitingHarness Harness => Hold.Harness;

    public WaitingRecheckClient Client => Hold.Harness.Client;

    public BookRequestResponse Request => Hold.Request;

    public ProviderActionLink? Link { get; set; } =
        new(new Uri("https://source.example.test/items/abc"), "Open the item page");

    public ProviderCheckOffer Check { get; set; } = new(false);

    public ProviderAcquisitionJob Job => _job ?? throw new InvalidOperationException("No job is waiting yet.");

    public static async Task<ApprovalScenario> CreateAsync() => new(await HoldScenario.CreateAsync());

    public static ExternalProviderJobStatus Offering(
        string jobId, string offerId, ProviderActionLink? link, IReadOnlyList<ProviderApprovalAction> actions,
        ProviderCheckOffer? check = null, ProviderAuthorizationState authorization = ProviderAuthorizationState.None) => new(
        jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-approval",
        new ProviderInteraction(
            "approval", "Choose how this copy may be downloaded.", null, true, null,
            new ProviderApprovalOffer(offerId, actions, "I have checked that my account can take this download now."),
            link, null, check ?? new ProviderCheckOffer(false)),
        null, null, 60, new ProviderAuthorization(authorization), []);

    /// <summary>Approved and waiting for a condition: no offer on screen, an authorization that holds the format.</summary>
    public static ExternalProviderJobStatus Approved(string jobId) => new(
        jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
        new ProviderInteraction("external-action", "Waiting.", null, true, null),
        null, null, 60,
        new ProviderAuthorization(
            ProviderAuthorizationState.Active, "when-free", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)),
        [new ProviderJobEvent("approved-1", DateTimeOffset.UtcNow, "approved", null, "when-free", false, false)]);

    /// <summary>The source offers these choices under this offer id, on the one job that is waiting.</summary>
    public async Task OfferAsync(string offerId, params ProviderApprovalAction[] actions)
    {
        if (_job is null)
        {
            await Hold.StartAsync("approved-copy");
        }

        Client.OnApprove = _ =>
        {
            Client.StatusOverride = id => Approved(id);
            return new ProviderApprovalResult(ProviderApprovalResultKind.Applied, Approved(ProviderJobId));
        };
        Client.OnCheck = () => new ProviderApprovalResult(
            ProviderApprovalResultKind.Applied, Offering(ProviderJobId, offerId, Link, actions, Check));
        Client.StatusOverride = id => Offering(id, offerId, Link, actions, Check);
        _job = await Hold.JobAsync(Reference);
        await PollAsync();
        _job = await Hold.JobAsync(Reference);
    }

    /// <summary>
    /// The real route to an approval: a supervised search finds a copy that needs one, and an administrator requests it.
    /// The source creates the job waiting, as it must, so it has not run.
    /// </summary>
    public async Task RequestSupervisedCopyAsync()
    {
        await SupervisedSetup.EnableAsync(Harness, graceMinutes: 0);
        Client.SubmitState = ProviderAcquisitionJobLifecycleState.Waiting;
        Client.Script = search => SupervisedSetup.OnlyWhenAskedForSupervisedCopies(search)
            .Select(candidate => candidate with { SourceSummary = SourceSummary }).ToArray();
        Assert.AreEqual(1, await SupervisedSetup.PassAsync(Harness), "The supervised search ran.");
        var response = await Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{Request.Id}/formats/{Request.Formats.Single().FormatId}" +
            "/direct-acquisitions/waiting-source/approval-1?supervisedSearch=true&confirmLowConfidenceMatch=true", null);
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync());
        Reference = "approval-1";
        _job = await Hold.JobAsync(Reference);
    }

    /// <summary>An ordinary search finds this copy; a supervised one still finds the copy that needs approval.</summary>
    public void NormalSourceHas(string reference) => Client.Script = search => search.Fallback
        ? SupervisedSetup.OnlyWhenAskedForSupervisedCopies(search)
        : [WaitingRecheckClient.Identifier(reference, search)];

    /// <summary>A poll now, as if the job's usual wait had passed. A job that has ended is never polled again.</summary>
    public async Task PollAsync()
    {
        await Harness.ReadAsync(database => database.ProviderAcquisitionJobs
            .Where(job => job.LifecycleState != ProviderAcquisitionJobLifecycleState.Completed &&
                job.LifecycleState != ProviderAcquisitionJobLifecycleState.Failed &&
                job.LifecycleState != ProviderAcquisitionJobLifecycleState.Cancelled)
            .ExecuteUpdateAsync(set => set.SetProperty(job => job.NextPollAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await Harness.PollAsync();
    }

    private string ProviderJobId => Job.ProviderJobId!;

    public Task<ProviderAcquisitionJob> ReloadJobAsync() => Hold.JobAsync(Reference);

    public async Task<ProviderApprovalsResponse> GetAsync() =>
        (await Harness.Admin.GetFromJsonAsync<ProviderApprovalsResponse>($"/api/v1/admin/requests/{Request.Id}/approvals"))!;

    public Task<Answer> ApproveAsync(string offerId, string actionId, bool acknowledged, bool confirmed = true) =>
        PostAsync("approve", new ApproveProviderCopyRequest(offerId, actionId, confirmed, acknowledged));

    public Task<Answer> CheckAsync() => PostAsync("check", null);

    private async Task<Answer> PostAsync(string action, ApproveProviderCopyRequest? body)
    {
        var path = $"/api/v1/admin/requests/provider-interactions/{Job.Id}/{action}";
        using var response = body is null
            ? await Harness.Admin.PostAsync(path, null)
            : await Harness.Admin.PostAsJsonAsync(path, body);
        var parsed = response.StatusCode == HttpStatusCode.NotFound
            ? null
            : await response.Content.ReadFromJsonAsync<ProviderApprovalCommandResponse>();
        return new(response.StatusCode, parsed);
    }

    public Task<List<AuditEvent>> AuditAsync(string action) =>
        Harness.ReadAsync(database => database.AuditEvents.AsNoTracking().Where(entry => entry.Action == action).ToListAsync());

    /// <summary>A second job for the same format, waiting or running at the source.</summary>
    public async Task OtherJobAsync(string reference, bool running)
    {
        await Hold.StartAsync(reference);
        var other = await Hold.JobAsync(reference);
        var current = Client.StatusOverride!;
        Client.StatusOverride = id => id == other.ProviderJobId && running
            ? new ExternalProviderJobStatus(id, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 60)
            : current(id);
        await Harness.PollAsync();
    }

    /// <summary>A copy of the format is in the library: trusted, or held until a person decides about it.</summary>
    public async Task ReceiveACopyAsync(bool heldForADecision = false) => await Harness.ReadAsync(async database =>
    {
        var workId = (await database.BookRequests.SingleAsync()).WorkId;
        var now = DateTimeOffset.UtcNow;
        var asset = new MediaAsset(workId, null, RequestMediaType.Ebook, ".epub", "book.epub", "stored-" + Guid.NewGuid().ToString("N"),
            10, new string('c', 64), "application/epub+zip", Request.Formats.Single().FormatId, null, now);
        if (!heldForADecision)
        {
            asset.TransitionStorageState(MediaAssetStorageState.Processing, now);
            asset.TransitionStorageState(MediaAssetStorageState.Trusted, now);
        }
        database.MediaAssets.Add(asset);
        await database.SaveChangesAsync();
        return 0;
    });

    public ValueTask DisposeAsync() => Hold.DisposeAsync();

    internal sealed record Answer(HttpStatusCode Status, ProviderApprovalCommandResponse? Body);
}
