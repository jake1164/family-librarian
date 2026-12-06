using System.Net;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

// An approval or a check answers with the job's current status, which can already be terminal (docs/04 §8c). The answer
// must go through the same terminal processing as a status poll: delivery and validation for a finished copy, failure
// and approval-ended bookkeeping for an ended one, and the protective hold while an ended job's authorization is
// uncertain. These go the real way, through the endpoints and the background poller, with a real database.

/// <summary>A terminal status in the answer to an approval or a check.</summary>
[TestClass]
public sealed class ProviderApprovalTerminalResponseEndpointTests
{
    private static ExternalProviderJobStatus Terminal(string jobId, string outcome) => outcome switch
    {
        "completed" => new(
            jobId, ProviderAcquisitionJobLifecycleState.Completed, null, null, null, null, null,
            new ProviderAuthorization(ProviderAuthorizationState.Submitted, "when-free", false, DateTimeOffset.UtcNow)),
        "failed-ended" => new(
            jobId, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("APPROVAL_EXPIRED", "The approval ran out.", false, null, null), null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended)),
        "cancelled-ended" => new(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended)),
        "failed-uncertain" => new(
            jobId, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("DOWNLOAD_FAILED", "The download failed.", false, null, null), 60,
            new ProviderAuthorization(ProviderAuthorizationState.Uncertain, "when-free", false, DateTimeOffset.UtcNow)),
        "cancelled-uncertain" => new(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, 60,
            new ProviderAuthorization(ProviderAuthorizationState.Uncertain, "when-free", false, DateTimeOffset.UtcNow)),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null)
    };

    /// <summary>A job offered for approval whose source can also check again, with the answer to the command set.</summary>
    private static async Task<ApprovalScenario> ScenarioAnsweringAsync(string via, string outcome)
    {
        var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        scenario.Check = new ProviderCheckOffer(true, null, 5);
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var providerJobId = scenario.Job.ProviderJobId!;
        ProviderApprovalResult Answer()
        {
            scenario.Client.StatusOverride = id => Terminal(id, outcome);
            return new ProviderApprovalResult(ProviderApprovalResultKind.Applied, Terminal(providerJobId, outcome));
        }

        if (via == "approve")
        {
            scenario.Client.OnApprove = _ => Answer();
        }
        else
        {
            scenario.Client.OnCheck = Answer;
        }

        return scenario;
    }

    private static async Task<ApprovalScenario.Answer> CommandAsync(ApprovalScenario scenario, string via) =>
        via == "approve"
            ? await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false)
            : await scenario.CheckAsync();

    private sealed record Recorded(
        DateTimeOffset? FailedAtUtc, int DeclinedCandidates, int FailedAttempts, int EndedAttempts, int EndedNotifications,
        int Trusted);

    private static Task<Recorded> RecordedAsync(ApprovalScenario scenario) => scenario.Harness.ReadAsync(async database =>
        new Recorded(
            (await database.RequestFormats.SingleAsync()).AcquisitionFailedAtUtc,
            await database.DeclinedRequestCandidates.CountAsync(),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.Failed ||
                attempt.Outcome == ProviderAttemptOutcome.Retrying),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.ApprovalEnded),
            await database.NotificationEvents.CountAsync(item => item.Category == NotificationCategories.ApprovalEnded),
            await database.MediaAssets.CountAsync(asset => asset.StorageState == MediaAssetStorageState.Trusted)));

    private static bool IsEnded(ProviderAcquisitionJob job) => job.LifecycleState is
        ProviderAcquisitionJobLifecycleState.Completed or ProviderAcquisitionJobLifecycleState.Failed
        or ProviderAcquisitionJobLifecycleState.Cancelled;

    [TestMethod]
    [DataRow("approve", "failed-ended")]
    [DataRow("approve", "cancelled-ended")]
    [DataRow("check", "failed-ended")]
    [DataRow("check", "cancelled-ended")]
    public async Task AnEndedStatusInACommandAnswerIsProcessedOnceAsAnApprovalThatEndedBeforeAnythingDownloaded(
        string via, string outcome)
    {
        await using var scenario = await ScenarioAnsweringAsync(via, outcome);
        scenario.NormalSourceHas("normal-copy");

        var answered = await CommandAsync(scenario, via);
        Assert.AreEqual("Applied", answered.Body!.Outcome, "The source's answer is reported as it was given.");

        // The same answer again, and the ordinary polls that follow, add nothing.
        var again = await CommandAsync(scenario, via);
        Assert.AreEqual(HttpStatusCode.Conflict, again.Status);
        await scenario.PollAsync();
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Failed, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow), "The format is released.");
        Assert.IsNull(job.NextPollAtUtc);
        var recorded = await RecordedAsync(scenario);
        Assert.IsNull(recorded.FailedAtUtc, "Not a failed acquisition.");
        Assert.AreEqual(0, recorded.DeclinedCandidates, "Nothing ruled out.");
        Assert.AreEqual(0, recorded.FailedAttempts, "No attempt used.");
        Assert.AreEqual(1, recorded.EndedAttempts, "The ledger says what happened, once.");
        Assert.AreEqual(1, recorded.EndedNotifications, "Administrators are told, once.");
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalEnded));
        CollectionAssert.Contains(scenario.Client.DeletedJobs, job.ProviderJobId, "Released at the source.");

        // Normal acquisition carries on.
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.Contains(scenario.Client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    [DataRow("approve")]
    [DataRow("check")]
    public async Task ACompletedStatusInACommandAnswerIsFetchedValidatedAndDeliveredOnce(string via)
    {
        await using var scenario = await ScenarioAnsweringAsync(via, "completed");

        var answered = await CommandAsync(scenario, via);
        Assert.AreEqual("Applied", answered.Body!.Outcome);
        var again = await CommandAsync(scenario, via);
        Assert.AreEqual(HttpStatusCode.Conflict, again.Status);
        await scenario.PollAsync();
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Completed, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.IsNotNull(job.LocalAcquisitionJobId, "Staged through the normal pipeline.");
        var outputs = await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.AsNoTracking()
            .Where(candidate => candidate.Id == job.Id).SelectMany(candidate => candidate.Outputs).ToListAsync());
        Assert.HasCount(1, outputs);
        Assert.IsNotNull(outputs[0].MediaAssetId, "Linked to the asset it became.");
        var recorded = await RecordedAsync(scenario);
        Assert.AreEqual(1, recorded.Trusted, "The copy passed its checks and is in the library, once.");
        Assert.AreEqual(0, recorded.FailedAttempts);
        Assert.AreEqual(0, recorded.EndedAttempts);
        Assert.IsNull(recorded.FailedAtUtc);
        Assert.AreEqual(1, scenario.Client.DeletedJobs.Count(id => id == job.ProviderJobId), "Released at the source once.");
    }

    [TestMethod]
    [DataRow("approve", "failed-uncertain")]
    [DataRow("approve", "cancelled-uncertain")]
    [DataRow("check", "failed-uncertain")]
    [DataRow("check", "cancelled-uncertain")]
    public async Task AnEndedStatusWithUncertainAuthorizationInACommandAnswerKeepsTheHoldAndKeepsReconciling(
        string via, string outcome)
    {
        await using var scenario = await ScenarioAnsweringAsync(via, outcome);
        var providerJobId = scenario.Job.ProviderJobId!;
        scenario.NormalSourceHas("normal-copy");

        var answered = await CommandAsync(scenario, via);
        Assert.AreEqual("Applied", answered.Body!.Outcome);

        // Contradictory: an add that may have happened cannot be both unknown and finished. Before anything else is
        // decided, the format stays held, the job stays open and nothing is released at the source.
        var held = await scenario.ReloadJobAsync();
        Assert.IsFalse(IsEnded(held), "Not ended on a contradictory report.");
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, held.FormatHold);
        Assert.IsTrue(held.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.IsNotNull(held.NextPollAtUtc, "Still polled, so the source can settle it.");
        CollectionAssert.DoesNotContain(scenario.Client.DeletedJobs, providerJobId);

        // The same answer again and ordinary polls change nothing either.
        Assert.AreEqual(HttpStatusCode.Conflict, (await CommandAsync(scenario, via)).Status);
        await scenario.PollAsync();
        await scenario.PollAsync();
        var polled = await scenario.ReloadJobAsync();
        Assert.IsFalse(IsEnded(polled));
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, polled.FormatHold);
        Assert.IsNotNull(polled.NextPollAtUtc);
        CollectionAssert.DoesNotContain(scenario.Client.DeletedJobs, providerJobId);
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy", "No competing download.");
        var undecided = await RecordedAsync(scenario);
        Assert.IsNull(undecided.FailedAtUtc);
        Assert.AreEqual(0, undecided.DeclinedCandidates);
        Assert.AreEqual(0, undecided.FailedAttempts);
        Assert.AreEqual(0, undecided.EndedAttempts);
        Assert.AreEqual(0, undecided.EndedNotifications);

        // Settled: the source now says plainly that the approval ended before anything was handed over.
        scenario.Client.StatusOverride = id => Terminal(id, "failed-ended");
        await scenario.PollAsync();
        await scenario.PollAsync();

        var settled = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Failed, settled.LifecycleState);
        Assert.IsFalse(settled.HoldsFormat(DateTimeOffset.UtcNow));
        var recorded = await RecordedAsync(scenario);
        Assert.AreEqual(1, recorded.EndedAttempts);
        Assert.AreEqual(1, recorded.EndedNotifications);
        Assert.AreEqual(0, recorded.FailedAttempts);
        Assert.IsNull(recorded.FailedAtUtc);
    }

    [TestMethod]
    public async Task ACheckAnsweredAsCancelledAtTheSourceWhileItWasInFlightIsProcessedOnceByTheNextPoll()
    {
        await using var scenario = await ScenarioAnsweringAsync("check", "cancelled-ended");
        scenario.NormalSourceHas("normal-copy");
        // Another administrator cancels at the source while the eligibility check is being read.
        scenario.Client.DuringCheck = () =>
        {
            scenario.Client.StatusOverride = id => Terminal(id, "cancelled-ended");
            return Task.CompletedTask;
        };

        var answered = await scenario.CheckAsync();

        Assert.AreEqual("Applied", answered.Body!.Outcome);
        Assert.AreEqual(1, scenario.Client.CheckCalls);
        Assert.AreEqual(0, (await RecordedAsync(scenario)).EndedAttempts, "Reconciled by the poll, not by the command.");
        await scenario.PollAsync();
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Failed, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow));
        var recorded = await RecordedAsync(scenario);
        Assert.AreEqual(1, recorded.EndedAttempts);
        Assert.AreEqual(1, recorded.EndedNotifications);
        Assert.AreEqual(0, recorded.FailedAttempts);
        Assert.IsNull(recorded.FailedAtUtc);
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.Contains(scenario.Client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    public async Task ACancelByAnAdministratorWhileACheckIsInFlightEndsTheJobWithoutBookkeepingTwice()
    {
        await using var scenario = await ScenarioAnsweringAsync("check", "cancelled-ended");
        Task<HttpResponseMessage>? cancel = null;
        scenario.Client.DuringCheck = async () =>
        {
            cancel = scenario.Harness.Admin.PostAsync(
                $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/cancel", null);
            await Task.Delay(500);
        };

        var answered = await scenario.CheckAsync();
        using var cancelled = await cancel!;
        await scenario.PollAsync();
        await scenario.PollAsync();

        // Whether the cancel is accepted or finds the job already ended, the job ends cancelled, once, and the format is
        // released with nothing recorded against the copy or the book.
        Assert.AreEqual("Applied", answered.Body!.Outcome);
        Assert.IsTrue(cancelled.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted or HttpStatusCode.Conflict,
            cancelled.StatusCode.ToString());
        var job = await scenario.ReloadJobAsync();
        Assert.IsTrue(job.LifecycleState is ProviderAcquisitionJobLifecycleState.Cancelled
            or ProviderAcquisitionJobLifecycleState.Failed, job.LifecycleState.ToString());
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow));
        var recorded = await RecordedAsync(scenario);
        Assert.AreEqual(0, recorded.FailedAttempts);
        Assert.IsNull(recorded.FailedAtUtc);
        Assert.IsLessThanOrEqualTo(1, recorded.EndedAttempts, "Never recorded twice.");
        Assert.IsLessThanOrEqualTo(1, recorded.EndedNotifications, "Never announced twice.");
    }
}
