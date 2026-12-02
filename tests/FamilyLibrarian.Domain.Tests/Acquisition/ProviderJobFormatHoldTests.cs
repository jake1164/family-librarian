using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Domain.Tests.Acquisition;

/// <summary>When an approved provider job keeps other automatic downloads of its requested format waiting.</summary>
[TestClass]
public sealed class ProviderJobFormatHoldTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AJobHoldsNothingUntilAnApprovalIsReported() => Assert.IsFalse(WaitingJob().HoldsFormat(Now));

    [TestMethod]
    public void AnApprovedHoldLapsesAtItsExpiry()
    {
        var job = WaitingJob();

        job.RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        Assert.IsTrue(job.HoldsFormat(Now.AddMinutes(59)));
        Assert.IsFalse(job.HoldsFormat(Now.AddHours(1)));
    }

    [TestMethod]
    public void AnApprovedHoldWithoutAStatedExpiryLastsUntilTheProviderSaysOtherwise()
    {
        var job = WaitingJob();

        job.RecordFormatHold(ProviderJobFormatHold.Approved, null, Now);

        Assert.IsTrue(job.HoldsFormat(Now.AddDays(30)));
    }

    [TestMethod]
    public void AnUnconfirmedHoldDoesNotLapseBecauseTheDownloadMayHaveStarted()
    {
        var job = WaitingJob();

        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, Now.AddHours(1), Now);

        Assert.IsTrue(job.HoldsFormat(Now.AddDays(2)));
    }

    [TestMethod]
    public void AReportedEndReleasesTheHold()
    {
        var job = WaitingJob();
        job.RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        job.RecordFormatHold(ProviderJobFormatHold.None, null, Now);

        Assert.IsFalse(job.HoldsFormat(Now));
        Assert.IsNull(job.FormatHoldExpiresAtUtc);
    }

    [TestMethod]
    public void AStatusUpdateOrRescheduleLeavesTheHoldAlone()
    {
        var job = WaitingJob();
        job.RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        job.ApplyStatus(
            ProviderAcquisitionJobLifecycleState.Waiting, null, null, null, null, null, null, null, null, null, null,
            Now.AddSeconds(30), Now);
        job.Reschedule(Now.AddMinutes(1), Now);

        Assert.IsTrue(job.HoldsFormat(Now));
    }

    [TestMethod]
    [DataRow("failed")]
    [DataRow("cancelled")]
    [DataRow("completed")]
    public void EveryWayOfEndingTheJobReleasesTheHold(string ending)
    {
        var job = WaitingJob();
        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);

        switch (ending)
        {
            case "failed":
                job.RecordFailure("AUTHORIZATION_EXPIRED", "Expired.", false, null, null, Now);
                break;
            case "cancelled":
                job.Cancel("Cancelled.", Now);
                break;
            default:
                job.ApplyStatus(
                    ProviderAcquisitionJobLifecycleState.Completed, null, null, null, null, null, null, null, null,
                    null, null, null, Now);
                break;
        }

        Assert.IsFalse(job.HoldsFormat(Now));
        Assert.AreEqual(ProviderJobFormatHold.None, job.FormatHold);

        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);
        Assert.IsFalse(job.HoldsFormat(Now), "an ended job can never take a hold again");
    }

    private static ProviderAcquisitionJob WaitingJob()
    {
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", null, "idem-key", "candidate-ref", null,
            null, Now);
        job.RecordSubmission("provider-job-1", ProviderAcquisitionJobLifecycleState.Waiting, Now, Now);
        return job;
    }
}
