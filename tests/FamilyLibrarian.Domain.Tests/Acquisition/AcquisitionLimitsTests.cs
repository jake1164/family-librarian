using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Domain.Tests.Acquisition;

[TestClass]
public sealed class AcquisitionLimitsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void FactoryDefaultsAreTheDocumentedOnesAndAreValid()
    {
        var defaults = AcquisitionLimitValues.FactoryDefaults;

        Assert.AreEqual(AcquisitionQuota.Of(200, QuotaPeriod.Daily), defaults.GlobalQuota);
        Assert.AreEqual(CapacityLimit.Of(100), defaults.GlobalOutstanding);
        Assert.AreEqual(5, defaults.MaxConcurrentWorkflows);
        Assert.AreEqual(AcquisitionQuota.Of(50, QuotaPeriod.Daily), defaults.UserQuota);
        Assert.AreEqual(CapacityLimit.Of(50), defaults.UserOutstanding);
        Assert.HasCount(0, defaults.Problems());
    }

    [TestMethod]
    public void ANewRowAcceptsAndProcessesAndFollowsTheFactoryDefaults()
    {
        var settings = new AcquisitionControlSettings(Now);

        Assert.IsTrue(settings.AcceptNewRequests);
        Assert.IsTrue(settings.ProcessQueue);
        Assert.IsFalse(settings.LimitsCustomized);
        Assert.AreEqual(AcquisitionLimitValues.FactoryDefaults, settings.Limits);
        Assert.AreEqual("UTC", settings.TimeZoneId);
    }

    [TestMethod]
    public void PausingDoesNotCustomiseTheLimitsAndSavingTheDefaultsGoesBackToFollowingThem()
    {
        var settings = new AcquisitionControlSettings(Now);
        settings.SetProcessQueue(false, null, Now);
        Assert.IsFalse(settings.LimitsCustomized);

        var tight = new AcquisitionLimitValues(
            AcquisitionQuota.Of(5, QuotaPeriod.Daily), CapacityLimit.Of(3), 1,
            AcquisitionQuota.Of(2, QuotaPeriod.Daily), CapacityLimit.Of(2));
        settings.SetLimits(tight, "UTC", null, Now);
        Assert.IsTrue(settings.LimitsCustomized);
        Assert.AreEqual(tight, settings.Limits);

        settings.SetLimits(AcquisitionLimitValues.FactoryDefaults, "UTC", null, Now);
        Assert.IsFalse(settings.LimitsCustomized);
        Assert.IsFalse(settings.ProcessQueue, "Resetting limits never changes a pause switch.");
    }

    [TestMethod]
    public void UnlimitedIsExplicitAndZeroMeansNothingNew()
    {
        Assert.IsTrue(CapacityLimit.NoLimit.HasRoomFor(1_000_000, 5));
        Assert.IsFalse(CapacityLimit.Of(0).HasRoomFor(0, 1));
        Assert.IsTrue(CapacityLimit.Of(2).HasRoomFor(1, 1));
        Assert.IsFalse(CapacityLimit.Of(2).HasRoomFor(1, 2));

        var zero = AcquisitionLimitValues.FactoryDefaults with { UserQuota = AcquisitionQuota.Of(0, QuotaPeriod.Daily) };
        Assert.HasCount(0, zero.Problems());
    }

    [TestMethod]
    public void EveryInvalidValueIsReportedAndRefused()
    {
        var invalid = new AcquisitionLimitValues(
            AcquisitionQuota.Of(-1, QuotaPeriod.Daily), CapacityLimit.Of(-1), 0,
            AcquisitionQuota.Of(AcquisitionLimitValues.MaxQuota + 1, (QuotaPeriod)99),
            CapacityLimit.Of(AcquisitionLimitValues.MaxOutstanding + 1));

        Assert.HasCount(6, invalid.Problems());
        Assert.ThrowsExactly<ArgumentException>(() => new AcquisitionControlSettings(Now).SetLimits(invalid, "UTC", null, Now));
    }

    [TestMethod]
    public void ConcurrencyIsAlwaysFinite()
    {
        Assert.HasCount(1, (AcquisitionLimitValues.FactoryDefaults with
        {
            MaxConcurrentWorkflows = AcquisitionLimitValues.MaxConcurrency + 1
        }).Problems());
    }

    [TestMethod]
    public void AnAccountAllowanceDistinguishesInheritedCustomAndUnlimited()
    {
        var allowance = new UserAcquisitionAllowance(Guid.NewGuid(), Now);
        Assert.IsTrue(allowance.InheritsEverything);
        Assert.IsNull(allowance.Quota);
        Assert.IsNull(allowance.Outstanding);

        allowance.Set(AllowanceMode.Custom, 3, QuotaPeriod.Weekly, AllowanceMode.Unlimited, 0, null, Now);
        Assert.AreEqual(AcquisitionQuota.Of(3, QuotaPeriod.Weekly), allowance.Quota);
        Assert.AreEqual(CapacityLimit.NoLimit, allowance.Outstanding);
        Assert.IsFalse(allowance.InheritsEverything);
    }

    [TestMethod]
    public void AFormatThatFailedCannotBeClassifiedAsAwaitingASource()
    {
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var format = request.Formats.Single();

        format.MarkAwaitingSource(Now);
        Assert.IsNotNull(format.AwaitingSourceSinceUtc);

        format.MarkAcquisitionFailed(Now);
        Assert.IsNull(format.AwaitingSourceSinceUtc);
        format.MarkAwaitingSource(Now);
        Assert.IsNull(format.AwaitingSourceSinceUtc);
    }

    [TestMethod]
    public void ClosingARequestClearsItsMarkersAndOnlyAPersonResolvesAFailure()
    {
        var user = Guid.NewGuid();
        var request = new BookRequest(user, Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var format = request.Formats.Single();
        format.MarkAcquisitionFailed(Now);

        request.MarkNeedsReview(RequestReviewCategory.SecurityOrIdentityFailure, "failed", Now);
        request.WithdrawReviewForSuccessfulAttempt("system", Now);
        Assert.IsNotNull(format.AcquisitionFailedAtUtc, "A system transition resolves nothing.");

        request.MarkNeedsReview(RequestReviewCategory.SecurityOrIdentityFailure, "failed", Now);
        request.TransitionTo(RequestStatus.PendingAcquisition, user, "try again", Now);
        Assert.IsNull(format.AcquisitionFailedAtUtc);

        format.MarkAwaitingSource(Now);
        request.Withdraw(user, Now);
        Assert.IsNull(format.AwaitingSourceSinceUtc);
    }

    [TestMethod]
    public void AnAdministratorFlaggingAnAwaitingRequestMakesItOutstandingAgain()
    {
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        request.Formats.Single().MarkAwaitingSource(Now);

        request.TransitionTo(RequestStatus.NeedsReview, Guid.NewGuid(), "look at this", Now);

        Assert.IsNull(request.Formats.Single().AwaitingSourceSinceUtc);
    }
}
