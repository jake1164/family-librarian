using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Domain.Tests.Acquisition;

/// <summary>
/// A withdrawal is intent on the job, not an ending: the job stays as the provider last reported it and keeps its format
/// held until the provider says what happened. Only a confirmed cancellation ends it.
/// </summary>
[TestClass]
public sealed class ProviderJobWithdrawalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static ProviderAcquisitionJob SubmittedJob()
    {
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", null, "key", "candidate", null, null,
            Now.AddMinutes(-10));
        job.RecordSubmission("provider-job", ProviderAcquisitionJobLifecycleState.Running, Now.AddHours(1), Now.AddMinutes(-9));
        return job;
    }

    [TestMethod]
    public void RecordingAWithdrawalChangesNeitherTheLifecycleNorTheHoldAndMakesTheJobDueAtOnce()
    {
        var job = SubmittedJob();
        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);

        Assert.IsTrue(job.RequestWithdrawal(ProviderJobWithdrawalReason.NoRemainingDemand, Now));

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, job.LifecycleState);
        Assert.IsTrue(job.HoldsFormat(Now.AddDays(5)), "Requesting a cancellation releases nothing.");
        Assert.AreEqual(Now, job.NextPollAtUtc);
        Assert.AreEqual(Now, job.WithdrawalRequestedAtUtc);
    }

    [TestMethod]
    public void RecordingIsIdempotentAndKeepsTheFirstReason()
    {
        var job = SubmittedJob();
        Assert.IsTrue(job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now));

        Assert.IsFalse(job.RequestWithdrawal(ProviderJobWithdrawalReason.FormatFulfilled, Now.AddMinutes(5)));

        Assert.AreEqual(ProviderJobWithdrawalReason.RequestClosed, job.WithdrawalReason);
        Assert.AreEqual(Now, job.WithdrawalRequestedAtUtc);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Completed)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled)]
    public void AJobThatAlreadyEndedIsNeverWithdrawn(ProviderAcquisitionJobLifecycleState ended)
    {
        var job = SubmittedJob();
        if (ended == ProviderAcquisitionJobLifecycleState.Failed)
            job.RecordFailure("X", "x", false, null, null, Now);
        else if (ended == ProviderAcquisitionJobLifecycleState.Cancelled)
            job.Cancel("x", Now);
        else
            job.ApplyStatus(ended, null, null, null, null, null, null, null, null, null, null, null, Now);

        Assert.IsFalse(job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now));
        Assert.AreEqual(ProviderJobWithdrawalState.None, job.WithdrawalState);
    }

    [TestMethod]
    public void AnAttemptIsRecordedWithItsEvidenceAndWhenTheNextIsDue()
    {
        var job = SubmittedJob();
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);

        job.RecordWithdrawalAttempt("The source could not be reached.", Now.AddMinutes(1), Now);
        job.RecordWithdrawalAttempt("The source could not be reached again.", Now.AddMinutes(3), Now.AddMinutes(1));

        Assert.AreEqual(2, job.WithdrawalAttempts);
        Assert.AreEqual(Now.AddMinutes(1), job.WithdrawalLastAttemptAtUtc);
        Assert.AreEqual("The source could not be reached again.", job.WithdrawalEvidence);
        Assert.AreEqual(Now.AddMinutes(3), job.NextPollAtUtc);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
    }

    [TestMethod]
    public void EvidenceIsBounded()
    {
        var job = SubmittedJob();
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);

        job.RecordWithdrawalAttempt(new string('x', 5_000), Now.AddMinutes(1), Now);

        Assert.AreEqual(ProviderAcquisitionJob.MaximumWithdrawalEvidenceLength, job.WithdrawalEvidence!.Length);
    }

    [TestMethod]
    public void AConfirmedCancellationEndsTheJobAndReleasesItsHold()
    {
        var job = SubmittedJob();
        job.RecordFormatHold(ProviderJobFormatHold.Approved, null, Now);
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);

        job.SettleWithdrawalCancelled("The source reported the job as cancelled.", Now.AddMinutes(1));

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual(ProviderAcquisitionJob.WithdrawnErrorCode, job.ErrorCode);
        Assert.IsFalse(job.HoldsFormat(Now.AddMinutes(2)));
        Assert.IsNull(job.NextPollAtUtc);
        Assert.AreEqual(Now.AddMinutes(1), job.WithdrawalSettledAtUtc);
    }

    [TestMethod]
    public void AnAddThatWasAlreadySentIsNotRecalledAndTheJobCarriesOnWithItsHold()
    {
        var job = SubmittedJob();
        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);

        job.SettleWithdrawalNotRecalled("The source reported the job as running, authorization submitted.", Now.AddMinutes(1));

        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, job.LifecycleState, "It was not cancelled.");
        Assert.IsTrue(job.HoldsFormat(Now.AddMinutes(2)));
        Assert.AreEqual(Now.AddMinutes(1), job.NextPollAtUtc, "Ordinary processing resumes at once.");
        Assert.IsFalse(job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now.AddMinutes(2)),
            "It is not withdrawn a second time.");
    }

    [TestMethod]
    public void ARemovedProviderEndsTheJobAndSaysSo()
    {
        var job = SubmittedJob();
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);

        job.SettleWithdrawalAbandoned("The source was removed before it confirmed the cancellation.", Now);

        Assert.AreEqual(ProviderJobWithdrawalState.Abandoned, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
    }

    [TestMethod]
    public void NothingCanBeSettledOrRetriedWithoutAPendingWithdrawal()
    {
        var job = SubmittedJob();

        Assert.IsFalse(job.RetryWithdrawalNow(Now));
        Assert.Throws<InvalidOperationException>(() => job.SettleWithdrawalCancelled("x", Now));
        Assert.Throws<InvalidOperationException>(() => job.SettleWithdrawalNotRecalled("x", Now));
        Assert.Throws<InvalidOperationException>(() => job.RecordWithdrawalAttempt("x", Now, Now));
    }

    [TestMethod]
    public void AnAdministratorRetryOnlyMakesAPendingWithdrawalDue()
    {
        var job = SubmittedJob();
        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, Now);
        job.RecordWithdrawalAttempt("down", Now.AddHours(1), Now);

        Assert.IsTrue(job.RetryWithdrawalNow(Now.AddMinutes(2)));

        Assert.AreEqual(Now.AddMinutes(2), job.NextPollAtUtc);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(1, job.WithdrawalAttempts, "A retry is not an attempt until it is made.");
    }

    [TestMethod]
    public void AFiniteApprovedHoldDoesNotLapseWhileItsWithdrawalIsUnconfirmed()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", null, "key", "candidate", null, null, now);
        job.RecordSubmission("provider-job", ProviderAcquisitionJobLifecycleState.Waiting, now, now);
        job.RecordFormatHold(ProviderJobFormatHold.Approved, now.AddHours(1), now);
        Assert.IsFalse(job.HoldsFormat(now.AddHours(2)), "A wanted copy's finite approval still lapses.");

        job.RequestWithdrawal(ProviderJobWithdrawalReason.RequestClosed, now);

        Assert.IsTrue(job.HoldsFormat(now.AddHours(2)), "Time passing does not say whether the add happened.");
        job.SettleWithdrawalCancelled("The source confirmed it.", now.AddHours(2));
        Assert.IsFalse(job.HoldsFormat(now.AddHours(2)));
    }

    [TestMethod]
    public void ApprovalWithNoExpiryNeverLapsAndNoWithdrawalIsInferredFromTimePassing()
    {
        var job = SubmittedJob();
        job.RecordFormatHold(ProviderJobFormatHold.Approved, null, Now);

        Assert.IsTrue(job.HoldsFormat(Now.AddDays(3_650)));
        Assert.AreEqual(ProviderJobWithdrawalState.None, job.WithdrawalState);
    }
}
