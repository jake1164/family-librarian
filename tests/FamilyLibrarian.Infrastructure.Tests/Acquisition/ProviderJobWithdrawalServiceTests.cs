using System.Net;
using System.Reflection;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Acquisition;

/// <summary>
/// What the provider's own report means for a pending withdrawal: the cases of the agreed contract (Rev2 8.1, withdrawal
/// and the already-sent boundary), one report at a time. Nothing here is decided by the request to cancel, only by what the
/// provider says afterwards.
/// </summary>
[TestClass]
public sealed class ProviderJobWithdrawalServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static ExternalProviderJobStatus Status(
        ProviderAcquisitionJobLifecycleState state, ProviderAuthorizationState? authorization = null, int? pollAfter = null) =>
        new("provider-job", state, null, null, null, null, pollAfter,
            authorization is { } value ? new ProviderAuthorization(value) : null);

    private static ProviderAcquisitionJob PendingJob(ProviderJobFormatHold hold = ProviderJobFormatHold.None)
    {
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", null, "key", "candidate", null, null,
            Now.AddMinutes(-10));
        job.RecordSubmission("provider-job", ProviderAcquisitionJobLifecycleState.Running, Now.AddHours(1), Now.AddMinutes(-9));
        job.RecordFormatHold(hold, null, Now.AddMinutes(-8));
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);
        return job;
    }

    private static ProviderAcquisitionJob UnsubmittedPendingJob(bool optIn = false, string? instanceId = null)
    {
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", instanceId, "saved-key", "candidate", null, null,
            Now.AddMinutes(-10), acquireWithdrawalOptIn: optIn);
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);
        return job;
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Active)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.None)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed, ProviderAuthorizationState.Ended)]
    public async Task AJobTheProviderEndedWithNoAddInDoubtIsCancelledAndItsFormatReleased(
        ProviderAcquisitionJobLifecycleState reported, ProviderAuthorizationState? authorization)
    {
        var context = new Context { OnStatus = _ => Status(reported, authorization) };
        var job = PendingJob(ProviderJobFormatHold.Approved);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(Now));
        CollectionAssert.AreEqual(new List<string> { "provider-job" }, context.CancelRequests);
        Assert.AreEqual(1, context.Saves);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed)]
    public async Task AnEndedJobWhoseAddIsUncertainIsNeverTreatedAsCancelledAndKeepsTheFormatHeld(
        ProviderAcquisitionJobLifecycleState reported)
    {
        var context = new Context { OnStatus = _ => Status(reported, ProviderAuthorizationState.Uncertain, pollAfter: 5) };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.AreEqual(Now.AddSeconds(30), job.NextPollAtUtc, "Polled at the source's pace, never faster than 30 seconds.");
        Assert.AreEqual(1, job.WithdrawalAttempts);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting)]
    public async Task AnAddInDoubtOnALiveJobKeepsTheWithdrawalPendingAndTheFormatHeld(
        ProviderAcquisitionJobLifecycleState reported)
    {
        var context = new Context { OnStatus = _ => Status(reported, ProviderAuthorizationState.Uncertain) };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(job.HoldsFormat(Now.AddDays(1)));
        Assert.AreEqual(Now.AddSeconds(60), job.NextPollAtUtc);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled)]
    public async Task AnAddTheProviderHasSentIsNotRecalledWhateverItsJobStateIs(ProviderAcquisitionJobLifecycleState reported)
    {
        var context = new Context { OnStatus = _ => Status(reported, ProviderAuthorizationState.Submitted) };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, job.LifecycleState, "The job is untouched.");
        Assert.AreEqual(Now, job.NextPollAtUtc, "Ordinary processing picks it up at once.");
        Assert.AreEqual(0, context.Deletes, "Nothing the provider holds for an add that happened is released.");
    }

    [TestMethod]
    public async Task AFinishedDownloadIsNotRecalledEvenWithNoAuthorizationReported()
    {
        var context = new Context { OnStatus = _ => Status(ProviderAcquisitionJobLifecycleState.Completed) };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
    }

    [TestMethod]
    [DataRow(ProviderAuthorizationState.Active)]
    [DataRow(ProviderAuthorizationState.None)]
    [DataRow(ProviderAuthorizationState.Ended)]
    public async Task ACancellationThatHasNotTakenEffectIsAskedAgainSoonAndTheHoldIsKept(ProviderAuthorizationState authorization)
    {
        var context = new Context { OnStatus = _ => Status(ProviderAcquisitionJobLifecycleState.Waiting, authorization) };
        var job = PendingJob(ProviderJobFormatHold.Approved);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(Now.AddSeconds(10), job.NextPollAtUtc);
        Assert.AreEqual(1, job.WithdrawalAttempts);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
    }

    [TestMethod]
    public async Task ARepeatedPassAsksAgainAndSettlesTheSameJobOnce()
    {
        var reports = new Queue<ExternalProviderJobStatus>(
        [
            Status(ProviderAcquisitionJobLifecycleState.Running),
            Status(ProviderAcquisitionJobLifecycleState.Running),
            Status(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended)
        ]);
        var context = new Context { OnStatus = _ => reports.Dequeue() };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        // A late duplicate after it settled does nothing at all.
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(3, context.CancelRequests.Count, "Idempotent: each pass repeats the same request, never a different one.");
        Assert.AreEqual(2, job.WithdrawalAttempts, "Only unsettled passes are attempts.");
        Assert.AreEqual(1, context.Audits.Count(entry => entry == AuditSettled));
    }

    [TestMethod]
    public async Task AProviderThatNoLongerKnowsTheJobHasNothingLeftToCancel()
    {
        var context = new Context
        {
            OnStatus = _ => throw new HttpRequestException("gone", null, HttpStatusCode.NotFound)
        };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        StringAssert.Contains(job.WithdrawalEvidence, "404");
        Assert.AreEqual(0, context.Deletes, "There is nothing to delete at a provider that has no such job.");
    }

    [TestMethod]
    public async Task AnUnreachableProviderLeavesTheJobExactlyAsItWasAndBacksOff()
    {
        var context = new Context { OnCancel = _ => throw new HttpRequestException("down"), OnStatus = _ => throw new HttpRequestException("down") };
        var job = PendingJob(ProviderJobFormatHold.Approved);
        var before = job.LifecycleState;

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        var first = job.NextPollAtUtc!.Value;
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        var second = job.NextPollAtUtc!.Value;
        for (var i = 0; i < 20; i++)
        {
            await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        }

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(before, job.LifecycleState);
        Assert.IsTrue(job.HoldsFormat(Now), "A failed or timed-out cancellation releases nothing.");
        Assert.AreEqual(Now.AddSeconds(15), first);
        Assert.AreEqual(Now.AddSeconds(30), second);
        Assert.AreEqual(Now.AddMinutes(15), job.NextPollAtUtc, "The wait is capped; it is never given up on.");
        Assert.AreEqual(22, job.WithdrawalAttempts);
    }

    [TestMethod]
    public async Task ATimedOutCancellationIsReadBackFromTheProvidersOwnStatus()
    {
        // The cancel call timed out, but the provider had received it: its status settles the matter either way.
        var context = new Context
        {
            OnCancel = _ => throw new TaskCanceledException("timeout"),
            OnStatus = _ => Status(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended)
        };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
    }

    [TestMethod]
    public async Task AnUnreadableStatusIsNeverTakenAsAConfirmation()
    {
        var context = new Context { OnStatus = _ => throw new ExternalProviderProtocolException("not a status") };
        var job = PendingJob();

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
    }

    [TestMethod]
    public async Task AnApplicationShutdownIsNotAProviderFailure()
    {
        using var shutdown = new CancellationTokenSource();
        var context = new Context { OnStatus = _ => throw new OperationCanceledException(shutdown.Token) };
        await shutdown.CancelAsync();
        var job = PendingJob();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => context.Service.ProcessAsync(job, context.Provider, null, shutdown.Token));

        Assert.AreEqual(0, job.WithdrawalAttempts, "The attempt is not recorded; the same withdrawal is simply still due.");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
    }

    [TestMethod]
    public async Task ARemovedProviderRegistrationEndsTheJobAsAbandonedNotAsCancelledByTheSource()
    {
        var context = new Context();
        var job = PendingJob();

        await context.Service.AbandonAsync(job, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Abandoned, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsEmpty(context.CancelRequests);
    }

    [TestMethod]
    public async Task AMissingJobDoesNotReleaseAnApprovedHold()
    {
        var context = new Context
        {
            OnStatus = _ => throw new HttpRequestException("gone", null, HttpStatusCode.NotFound)
        };
        var job = PendingJob(ProviderJobFormatHold.Approved);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.HoldsFormat(Now), "An approved add may have been sent; a missing job does not say.");
        Assert.IsNotNull(job.NextPollAtUtc);
    }

    [TestMethod]
    public async Task ARemovedSourceDoesNotReleaseAnApprovedHold()
    {
        var context = new Context();
        var job = PendingJob(ProviderJobFormatHold.Approved);

        await context.Service.AbandonAsync(job, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.HoldsFormat(Now));
        Assert.IsNotNull(job.NextPollAtUtc);
    }

    [TestMethod]
    public async Task AJobWithoutAPendingWithdrawalIsNeverAskedAboutAtTheProvider()
    {
        var context = new Context();
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", null, "key", "candidate", null, null, Now);
        job.RecordSubmission("provider-job", ProviderAcquisitionJobLifecycleState.Running, Now, Now);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.IsEmpty(context.CancelRequests);
        Assert.AreEqual(ProviderJobWithdrawalState.None, job.WithdrawalState);
    }

    // ---- a known uncertain add is never settled by an answer that does not resolve it ------------------------------------------

    [TestMethod]
    public async Task AMissingJobDoesNotResolveAKnownUncertainAddAndTheFormatStaysHeld()
    {
        var context = new Context { OnStatus = _ => throw new HttpRequestException("gone", null, HttpStatusCode.NotFound) };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(job.HoldsFormat(Now));
        StringAssert.Contains(job.WithdrawalEvidence, "404");
        StringAssert.Contains(job.WithdrawalEvidence, "does not say whether");
        Assert.IsNotNull(job.NextPollAtUtc, "Reconciliation is retried, never dropped.");
        Assert.AreEqual(1, job.WithdrawalAttempts);
        Assert.AreEqual(0, context.Deletes);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed)]
    public async Task AnEndedJobWithNoAuthorizationDetailDoesNotResolveAKnownUncertainAdd(
        ProviderAcquisitionJobLifecycleState reported)
    {
        var context = new Context { OnStatus = _ => Status(reported) };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold, "The earlier doubt is not erased by silence.");
        StringAssert.Contains(job.WithdrawalEvidence, "no authorization");
    }

    [TestMethod]
    [DataRow(ProviderAuthorizationState.None)]
    [DataRow(ProviderAuthorizationState.Active)]
    public async Task AnEndedJobWhoseAuthorizationDoesNotSayItEndedDoesNotResolveAKnownUncertainAdd(ProviderAuthorizationState authorization)
    {
        var context = new Context { OnStatus = _ => Status(ProviderAcquisitionJobLifecycleState.Cancelled, authorization) };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
    }

    [TestMethod]
    public async Task AnEndedAuthorizationFinallyResolvesAKnownUncertainAddAndOnlyThenIsTheHoldReleased()
    {
        var reports = new Queue<ExternalProviderJobStatus>(
        [
            Status(ProviderAcquisitionJobLifecycleState.Cancelled),
            Status(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended)
        ]);
        var context = new Context { OnStatus = _ => reports.Dequeue() };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        Assert.IsTrue(job.HoldsFormat(Now));
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.IsFalse(job.HoldsFormat(Now));
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Completed, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Submitted)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running, ProviderAuthorizationState.Submitted)]
    public async Task AKnownUncertainAddThatTheSourceNowSaysHappenedIsReconciledOnTheSameJob(
        ProviderAcquisitionJobLifecycleState reported, ProviderAuthorizationState? authorization)
    {
        var context = new Context { OnStatus = _ => Status(reported, authorization) };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreEqual("provider-job", job.ProviderJobId, "The same job is reconciled; nothing new is made.");
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
    }

    [TestMethod]
    public async Task ARemovedSourceDoesNotResolveAKnownUncertainAddAndTheFormatStaysHeld()
    {
        var context = new Context();
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        await context.Service.AbandonAsync(job, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(job.HoldsFormat(Now));
        StringAssert.Contains(job.WithdrawalEvidence, "removed");
        Assert.AreEqual(Now.AddMinutes(15), job.NextPollAtUtc, "Slow, so a re-registered source can still reconcile it.");
        Assert.IsEmpty(context.CancelRequests);
    }

    // ---- a lost response is withdrawn at the source, never replayed ---------------------------------------------------------------

    [TestMethod]
    public async Task ASourceThatCannotWithdrawKeepsTheIntentAndTheHoldAndSendsNothing()
    {
        var context = new Context(features: []);
        var job = UnsubmittedPendingJob();

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsTrue(job.HoldsFormat(Now));
        StringAssert.Contains(job.WithdrawalEvidence, "cannot yet withdraw");
        Assert.AreEqual(Now.AddMinutes(15), job.NextPollAtUtc);
        Assert.IsEmpty(context.WithdrawRequests);
        Assert.IsEmpty(context.CancelRequests);
    }

    [TestMethod]
    public async Task AClientThatDoesNotImplementWithdrawalIsTreatedTheSameAsASourceWithoutIt()
    {
        var context = new Context { OnWithdraw = _ => throw new NotSupportedException() };
        var job = UnsubmittedPendingJob();

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.HoldsFormat(Now));
        Assert.AreEqual(Now.AddMinutes(15), job.NextPollAtUtc);
    }

    [TestMethod]
    public async Task AnUnreachableSourceDuringWithdrawalConcludesNothingAndBacksOffWithTheHoldKept()
    {
        var context = new Context { OnWithdraw = _ => throw new HttpRequestException("down") };
        var job = UnsubmittedPendingJob();

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);
        var first = job.NextPollAtUtc;
        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(Now.AddSeconds(15), first);
        Assert.AreEqual(Now.AddSeconds(30), job.NextPollAtUtc);
        Assert.IsTrue(job.HoldsFormat(Now));
        CollectionAssert.AreEqual(new List<string> { "saved-key", "saved-key" }, context.WithdrawRequests);
    }

    [TestMethod]
    public async Task AnUnreachableManifestDuringWithdrawalAlsoKeepsTheHoldAndBacksOff()
    {
        var context = new Context { OnManifest = () => throw new HttpRequestException("down") };
        var job = UnsubmittedPendingJob();

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.AreEqual(Now.AddSeconds(15), job.NextPollAtUtc);
        Assert.IsEmpty(context.WithdrawRequests);
    }

    [TestMethod]
    [DataRow("json")]
    [DataRow("protocol")]
    [DataRow("timeout")]
    public async Task AnAnswerThatCannotBeReadConcludesNothingAndKeepsTheHoldAndTheNextRetry(string failure)
    {
        var context = new Context
        {
            OnWithdraw = _ => throw (Exception)(failure switch
            {
                "json" => new System.Text.Json.JsonException("unreadable"),
                "protocol" => new ExternalProviderProtocolException("unreadable"),
                _ => new TimeoutException("unreadable")
            })
        };
        var job = UnsubmittedPendingJob();

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsTrue(job.HoldsFormat(Now));
        Assert.AreEqual(Now.AddSeconds(15), job.NextPollAtUtc);
        Assert.IsNotNull(job.WithdrawalEvidence);
        Assert.IsLessThanOrEqualTo(300, job.WithdrawalEvidence.Length);
    }

    [TestMethod]
    public async Task CallerCancellationDuringWithdrawalPropagatesAndConcludesNothing()
    {
        using var cancellation = new CancellationTokenSource();
        var context = new Context
        {
            OnWithdraw = _ =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            }
        };
        var job = UnsubmittedPendingJob();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            context.Service.RecoverAsync(job, context.Provider, null, cancellation.Token));

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
    }

    [TestMethod]
    public async Task AnOptedInRequestToTheSameInstanceThatTheSourceClosedWithNoJobIsSettled()
    {
        var context = new Context { OnWithdraw = _ => new ExternalProviderAcquireWithdrawal(null) };
        var job = UnsubmittedPendingJob(optIn: true, instanceId: "instance-a");

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(Now));
        Assert.IsNull(job.ProviderJobId);
        Assert.IsEmpty(context.CancelRequests, "There is no job to cancel.");
        CollectionAssert.AreEqual(new List<string> { "saved-key" }, context.WithdrawRequests);
    }

    [TestMethod]
    public async Task ALegacyRequestThatTheSourceClosedWithNoJobStaysPendingAndHeld()
    {
        var context = new Context { OnWithdraw = _ => new ExternalProviderAcquireWithdrawal(null) };
        var job = UnsubmittedPendingJob(optIn: false, instanceId: "instance-a");

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        AssertStillPendingAndHeld(job);
        StringAssert.Contains(job.WithdrawalEvidence, "legacy");
        Assert.AreEqual(Now.AddMinutes(15), job.NextPollAtUtc);
    }

    [TestMethod]
    public async Task ARequestSentToADifferentInstanceThatTheSourceClosedWithNoJobStaysPendingAndHeld()
    {
        var context = new Context { OnWithdraw = _ => new ExternalProviderAcquireWithdrawal(null), InstanceId = "instance-b" };
        var job = UnsubmittedPendingJob(optIn: true, instanceId: "instance-a");

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        AssertStillPendingAndHeld(job);
        StringAssert.Contains(job.WithdrawalEvidence, "different instance");
    }

    [TestMethod]
    [DataRow(null, "instance-a")]
    [DataRow("instance-a", null)]
    public async Task AnUnidentifiedInstanceThatTheSourceClosedWithNoJobStaysPendingAndHeld(string? sent, string? now)
    {
        var context = new Context { OnWithdraw = _ => new ExternalProviderAcquireWithdrawal(null), InstanceId = now };
        var job = UnsubmittedPendingJob(optIn: true, instanceId: sent);

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        AssertStillPendingAndHeld(job);
    }

    [TestMethod]
    public async Task ARecoveredCancelledJobIsReadForItsAuthorizationBeforeAnythingIsSettled()
    {
        // The answer names a job, but the job's own status still says the add may have happened.
        var context = new Context
        {
            OnWithdraw = _ => new ExternalProviderAcquireWithdrawal("provider-job"),
            OnStatus = _ => Status(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Uncertain)
        };
        var job = UnsubmittedPendingJob(optIn: true, instanceId: "instance-a");

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual("provider-job", job.ProviderJobId, "The recovered job is the one reconciled.");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Failed, job.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsNotNull(job.NextPollAtUtc, "Never pending on a job nothing will poll again.");
        CollectionAssert.AreEqual(new List<string> { "provider-job" }, context.CancelRequests);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed)]
    public async Task ARecoveredJobFromASourceThatReportsNoAuthorizationAtAllIsNotHeldForeverOnAPrecaution(
        ProviderAcquisitionJobLifecycleState reported)
    {
        // The precautionary hold only covers the time the job was unknown. A source with no restricted add to doubt (it
        // reports no authorization on any job) is judged by what it reports, as every other job is; a job that reports
        // `uncertain` or `submitted` is not (see the neighbouring cases).
        var context = new Context
        {
            OnWithdraw = _ => new ExternalProviderAcquireWithdrawal("provider-job"),
            OnStatus = _ => Status(reported, null)
        };
        var job = UnsubmittedPendingJob(optIn: true, instanceId: "instance-a");

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual("provider-job", job.ProviderJobId);
        Assert.AreNotEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsFalse(job.HoldsFormat(Now));
        CollectionAssert.AreEqual(new List<string> { "provider-job" }, context.CancelRequests);
    }

    [TestMethod]
    public async Task ARecoveredJobOnALaterPassKeepsUncertaintyReportedForThatJob()
    {
        ProviderAuthorizationState? authorization = ProviderAuthorizationState.Uncertain;
        var context = new Context
        {
            OnWithdraw = _ => new ExternalProviderAcquireWithdrawal("provider-job"),
            OnStatus = _ => Status(ProviderAcquisitionJobLifecycleState.Cancelled, authorization)
        };
        var job = UnsubmittedPendingJob(optIn: true, instanceId: "instance-a");

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);
        authorization = null;
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(job.HoldsFormat(Now));
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended, ProviderJobWithdrawalState.Cancelled)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Submitted, ProviderJobWithdrawalState.NotRecalled)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running, ProviderAuthorizationState.Submitted, ProviderJobWithdrawalState.NotRecalled)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Completed, null, ProviderJobWithdrawalState.NotRecalled)]
    public async Task ARecoveredJobIsReconciledByWhatTheSourceReportsForIt(
        ProviderAcquisitionJobLifecycleState reported, ProviderAuthorizationState? authorization, ProviderJobWithdrawalState expected)
    {
        var context = new Context
        {
            OnWithdraw = _ => new ExternalProviderAcquireWithdrawal("provider-job"),
            OnStatus = _ => Status(reported, authorization)
        };
        var job = UnsubmittedPendingJob();

        await context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(expected, job.WithdrawalState);
        Assert.AreEqual("provider-job", job.ProviderJobId);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting)]
    public async Task AnInconclusiveLiveStatusNeverClearsAKnownUncertainHold(ProviderAcquisitionJobLifecycleState live)
    {
        foreach (ProviderAuthorizationState? authorization in new ProviderAuthorizationState?[] { null, ProviderAuthorizationState.None })
        {
            var context = new Context { OnStatus = _ => Status(live, authorization) };
            var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

            await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

            Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState, $"{live}/{authorization}");
            Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold, $"{live}/{authorization}");
            Assert.IsTrue(job.HoldsFormat(Now.AddDays(1)), $"{live}/{authorization}");
            Assert.IsNotNull(job.NextPollAtUtc);
        }
    }

    [TestMethod]
    public async Task ASourceRemovedBeforeTheFirstRecoveryKeepsTheUncertainHoldAndRetryEvidence()
    {
        var context = new Context();
        var job = UnsubmittedPendingJob();
        Assert.AreEqual(ProviderJobFormatHold.None, job.FormatHold);

        await context.Service.AbandonAsync(job, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsTrue(job.HoldsFormat(Now.AddDays(30)));
        StringAssert.Contains(job.WithdrawalEvidence, "removed");
        Assert.AreEqual(Now.AddMinutes(15), job.NextPollAtUtc);
        Assert.IsEmpty(context.WithdrawRequests);
    }

    // ---- a withdrawal that no answer can settle is released after the waiting period ----------------------------------------------

    private static readonly TimeSpan AfterTheWait = ProviderJobWithdrawalService.UnconfirmableHoldPeriod;

    [TestMethod]
    [DataRow("unsupported")]
    [DataRow("legacy")]
    [DataRow("different-instance")]
    [DataRow("unidentified-instance")]
    [DataRow("not-found")]
    [DataRow("removed")]
    [DataRow("switched-off")]
    public async Task AWithdrawalThatNoAnswerCanSettleKeepsItsHoldForTheWholePeriodAndThenReleasesItWithANote(string why)
    {
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now.AddDays(-1));
        var context = new Context(why == "unsupported" ? [] : null)
        {
            Request = request,
            InstanceId = why switch { "different-instance" => "instance-b", "unidentified-instance" => null, _ => "instance-a" },
            OnWithdraw = _ => new ExternalProviderAcquireWithdrawal(null),
            OnStatus = _ => why == "switched-off"
                ? throw new HttpRequestException("down")
                : throw new HttpRequestException("gone", null, HttpStatusCode.NotFound)
        };
        var job = why switch
        {
            "not-found" => PendingJob(ProviderJobFormatHold.Unconfirmed),
            "switched-off" => PendingJob(ProviderJobFormatHold.Approved),
            _ => UnsubmittedPendingJob(optIn: why != "legacy", instanceId: "instance-a")
        };
        context.Provider.SetEnabled(why != "switched-off", null, Now);

        Task PassAsync() => why switch
        {
            "removed" => context.Service.AbandonAsync(job, CancellationToken.None),
            "not-found" or "switched-off" => context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None),
            _ => context.Service.RecoverAsync(job, context.Provider, null, CancellationToken.None)
        };

        context.UtcNow = Now + AfterTheWait - TimeSpan.FromSeconds(5);
        await PassAsync();

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.HoldsFormat(context.UtcNow));
        Assert.AreEqual(Now + AfterTheWait, job.NextPollAtUtc, "Never due later than the release.");
        StringAssert.Contains(job.WithdrawalEvidence, "released after 2026-12-08 12:00 UTC");
        Assert.IsLessThanOrEqualTo(ProviderAcquisitionJob.MaximumWithdrawalEvidenceLength, job.WithdrawalEvidence!.Length);
        Assert.IsFalse(request.StatusHistory.Any(entry => entry.IsNote));

        context.UtcNow = Now + AfterTheWait;
        await PassAsync();

        Assert.AreEqual(ProviderJobWithdrawalState.Released, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(context.UtcNow));
        Assert.IsNull(job.NextPollAtUtc);
        StringAssert.Contains(job.WithdrawalEvidence, "Released without confirmation");
        var note = request.StatusHistory.Single(entry => entry.IsNote);
        StringAssert.Contains(note.Reason, "example-source");
        StringAssert.Contains(note.Reason, "may still have downloaded");
        Assert.AreEqual(request.Status, note.ToStatus, "A note changes no status.");
        Assert.AreEqual(1, context.Audits.Count(entry => entry == AuditSettled));
        Assert.AreEqual(0, context.Deletes, "Nothing is deleted at a source that never confirmed.");
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.None)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed, ProviderAuthorizationState.Active)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Uncertain)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued, ProviderAuthorizationState.None)]
    public async Task AReachableSourceThatNeverSaysWhetherTheAddHappenedKeepsTheHoldForThePeriodAndThenReleasesItWithANote(
        ProviderAcquisitionJobLifecycleState reported, ProviderAuthorizationState? authorization)
    {
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now.AddDays(-1));
        var context = new Context { Request = request, OnStatus = _ => Status(reported, authorization) };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        context.UtcNow = Now + AfterTheWait - TimeSpan.FromSeconds(5);
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState, "Still asked, in case the source answers.");
        Assert.IsTrue(job.HoldsFormat(context.UtcNow));
        Assert.IsLessThanOrEqualTo(Now + AfterTheWait, job.NextPollAtUtc!.Value, "Never due later than the release.");
        Assert.IsFalse(request.StatusHistory.Any(entry => entry.IsNote));

        context.UtcNow = Now + AfterTheWait;
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Released, job.WithdrawalState);
        Assert.IsFalse(job.HoldsFormat(context.UtcNow));
        Assert.IsNull(job.NextPollAtUtc);
        StringAssert.Contains(job.WithdrawalEvidence, "Released without confirmation");
        StringAssert.Contains(request.StatusHistory.Single(entry => entry.IsNote).Reason, "may still have downloaded");
        Assert.AreEqual(1, context.Audits.Count(entry => entry == AuditSettled));
        Assert.AreEqual(0, context.Deletes, "Nothing is deleted at a source that never confirmed.");
    }

    [TestMethod]
    public async Task AnAnswerThatLaterResolvesTheDoubtSettlesTheJobInsteadOfReleasingIt()
    {
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now.AddDays(-1));
        var reported = ProviderAcquisitionJobLifecycleState.Cancelled;
        ProviderAuthorizationState? authorization = null;
        var context = new Context { Request = request, OnStatus = _ => Status(reported, authorization) };
        var job = PendingJob(ProviderJobFormatHold.Unconfirmed);

        context.UtcNow = Now + AfterTheWait - TimeSpan.FromHours(1);
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);

        authorization = ProviderAuthorizationState.Ended;
        context.UtcNow = Now + AfterTheWait - TimeSpan.FromMinutes(30);
        await context.Service.ProcessAsync(job, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState, "The source's own answer wins over the wait.");
        Assert.IsFalse(request.StatusHistory.Any(entry => entry.IsNote));
    }

    [TestMethod]
    public async Task AnEnabledSourceThatCannotBeReachedReleasesNothingHoweverLongItTakes()
    {
        var context = new Context
        {
            OnStatus = _ => throw new HttpRequestException("down"),
            OnManifest = () => throw new HttpRequestException("down")
        };
        context.Provider.SetEnabled(true, null, Now);
        var known = PendingJob(ProviderJobFormatHold.Approved);
        var lost = UnsubmittedPendingJob(optIn: true, instanceId: "instance-a");
        context.UtcNow = Now.AddDays(30);

        await context.Service.ProcessAsync(known, context.Provider, null, CancellationToken.None);
        await context.Service.RecoverAsync(lost, context.Provider, null, CancellationToken.None);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, known.WithdrawalState);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, lost.WithdrawalState);
        Assert.IsTrue(known.HoldsFormat(context.UtcNow));
        Assert.IsTrue(lost.HoldsFormat(context.UtcNow));
    }

    private static void AssertStillPendingAndHeld(ProviderAcquisitionJob job)
    {
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsTrue(job.HoldsFormat(Now.AddDays(30)));
        Assert.IsNull(job.ProviderJobId);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsNotNull(job.NextPollAtUtc);
    }

    [TestMethod]
    public void AJobThatEndsUnderneathAPendingWithdrawalNeverLeavesItDangling()
    {
        var failed = PendingJob();
        failed.RecordFailure("PROVIDER_TIMEOUT", "too long", false, null, null, Now);
        Assert.AreEqual(ProviderJobWithdrawalState.Abandoned, failed.WithdrawalState);

        var finished = PendingJob();
        finished.ApplyStatus(ProviderAcquisitionJobLifecycleState.Completed, null, null, null, null, null, null, null, null, null, null, null, Now);
        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, finished.WithdrawalState);

        var cancelled = PendingJob();
        cancelled.Cancel("part set abandoned", Now);
        Assert.AreEqual(ProviderJobWithdrawalState.Abandoned, cancelled.WithdrawalState);
        Assert.IsFalse(failed.IsWithdrawalPending || finished.IsWithdrawalPending || cancelled.IsWithdrawalPending);
    }

    private const string AuditSettled = "provider_job.withdrawal_settled";

    public sealed class Context
    {
        public Context(string[]? features = null)
        {
            Features = features ?? ["acquire-withdrawal"];
            Provider = new ExternalProvider("example-source", "Example", "https://example.test", Now);

            var store = DispatchProxy.Create<IProviderAcquisitionJobStore, StoreProxy>();
            ((StoreProxy)(object)store).Owner = this;
            var providers = DispatchProxy.Create<IExternalProviderStore, ProviderStoreProxy>();
            var requests = DispatchProxy.Create<IRequestRepository, RequestsProxy>();
            ((RequestsProxy)(object)requests).Owner = this;
            var client = DispatchProxy.Create<IExternalProviderClient, ClientProxy>();
            ((ClientProxy)(object)client).Owner = this;
            Service = new ProviderJobWithdrawalService(
                store, requests, providers, client, DispatchProxy.Create<ICredentialProtector, UnusedProxy>(),
                new RecordingAudit(this), new OwnerClock(this));
        }

        public ExternalProvider Provider { get; }

        public DateTimeOffset UtcNow { get; set; } = Now;

        public BookRequest? Request { get; init; }

        public ProviderJobWithdrawalService Service { get; }

        public Func<string, ExternalProviderJobStatus>? OnStatus { get; init; }

        public Action<string>? OnCancel { get; init; }

        public Func<string, ExternalProviderAcquireWithdrawal>? OnWithdraw { get; init; }

        public Func<ExternalProviderManifest>? OnManifest { get; init; }

        public string[] Features { get; }

        /// <summary>The instance the source's live manifest identifies.</summary>
        public string? InstanceId { get; init; } = "instance-a";

        public List<string> WithdrawRequests { get; } = [];

        public List<string> CancelRequests { get; } = [];

        public List<string> Audits { get; } = [];

        public int Saves { get; set; }

        public int Deletes { get; set; }
    }

    public class ClientProxy : DispatchProxy
    {
        internal Context Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IExternalProviderClient.CancelAcquireAsync):
                    Owner.CancelRequests.Add((string)args![2]!);
                    Owner.OnCancel?.Invoke((string)args![2]!);
                    return Task.CompletedTask;
                case nameof(IExternalProviderClient.GetAcquireStatusAsync):
                    return Task.FromResult(Owner.OnStatus!((string)args![2]!));
                case nameof(IExternalProviderClient.GetManifestAsync):
                    return Task.FromResult(Owner.OnManifest?.Invoke() ?? new ExternalProviderManifest(
                        ["2"], "2", Owner.InstanceId, "example-source", "Example", "1.0.0",
                        new ProviderCapabilities(["ebook"], ["search", "acquire"], Owner.Features), null, null, null));
                case nameof(IExternalProviderClient.WithdrawAcquireAsync):
                    Owner.WithdrawRequests.Add((string)args![2]!);
                    return Task.FromResult(Owner.OnWithdraw!((string)args![2]!));
                case nameof(IExternalProviderClient.TryDeleteAcquireAsync):
                    Owner.Deletes++;
                    return Task.FromResult(true);
                default:
                    throw new AssertFailedException($"{targetMethod?.Name} is not expected.");
            }
        }
    }

    public class StoreProxy : DispatchProxy
    {
        internal Context Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IProviderAcquisitionJobStore.SaveChangesAsync))
            {
                Owner.Saves++;
                return Task.CompletedTask;
            }

            if (targetMethod?.Name == nameof(IProviderAcquisitionJobStore.TrySettleWithdrawalWithoutReceiptAsync))
            {
                ((ProviderAcquisitionJob)args![0]!).SettleWithdrawalCancelled((string)args[2]!, (DateTimeOffset)args[3]!);
                Owner.Saves++;
                return Task.FromResult(true);
            }

            throw new AssertFailedException($"{targetMethod?.Name} is not expected.");
        }
    }

    public class RequestsProxy : DispatchProxy
    {
        internal Context Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IRequestRepository.FindRequestForAdminAsync)
                ? Task.FromResult(Owner.Request)
                : throw new AssertFailedException($"{targetMethod?.Name} is not expected.");
    }

    public class ProviderStoreProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IExternalProviderStore.FindAsync)
                ? Task.FromResult<ExternalProvider?>(null)
                : throw new AssertFailedException($"{targetMethod?.Name} is not expected.");
    }

    public class UnusedProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new AssertFailedException($"{targetMethod?.Name} is not expected.");
    }

    private sealed class RecordingAudit(Context owner) : IAuditWriter
    {
        public Task WriteAsync(string action, string subjectType, string? subjectId, object? detail, CancellationToken cancellationToken)
        {
            owner.Audits.Add(action);
            return Task.CompletedTask;
        }
    }

    private sealed class OwnerClock(Context owner) : IClock
    {
        public DateTimeOffset UtcNow => owner.UtcNow;
    }
}
