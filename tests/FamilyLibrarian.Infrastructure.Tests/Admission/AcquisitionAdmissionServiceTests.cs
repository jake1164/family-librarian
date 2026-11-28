using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Admission;

[TestClass]
public sealed class AcquisitionAdmissionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    private sealed class MovingClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = Now;
    }

    private static AcquisitionLimitValues Limits(
        AcquisitionQuota? globalQuota = null, CapacityLimit? globalOutstanding = null,
        AcquisitionQuota? userQuota = null, CapacityLimit? userOutstanding = null) => new(
        globalQuota ?? AcquisitionQuota.NoLimit(), globalOutstanding ?? CapacityLimit.NoLimit, 5,
        userQuota ?? AcquisitionQuota.NoLimit(), userOutstanding ?? CapacityLimit.NoLimit);

    private static (AcquisitionAdmissionService Service, FakeAcquisitionLimitStore Store, MovingClock Clock) Create(
        AcquisitionLimitValues limits)
    {
        var store = new FakeAcquisitionLimitStore { Settings = new AcquisitionControlSettings(Now) };
        store.Settings.SetLimits(limits, "UTC", null, Now);
        var clock = new MovingClock();
        return (new AcquisitionAdmissionService(store, clock), store, clock);
    }

    private static void Charge(FakeAcquisitionLimitStore store, Guid user, DateTimeOffset at) =>
        store.AddCharge(new AcquisitionCharge(Guid.NewGuid(), Guid.NewGuid(), user, at));

    private static OpenAcquisition Open(
        Guid owner, bool awaiting = false, Guid? formatId = null, RequestStatus status = RequestStatus.PendingAcquisition) => new(
        formatId ?? Guid.NewGuid(), Guid.NewGuid(), owner, RequestMediaType.Ebook, status, null,
        awaiting ? Now : null, null, owner, [new OpenAcquisitionParticipant(owner, true, false, Now, null)]);

    private static Task<AcquisitionRestriction?> CheckAsync(AcquisitionAdmissionService service, Guid user, int units = 1) =>
        service.CheckAsync(AdmissionDemand.New(user, units), user, CancellationToken.None);

    [TestMethod]
    [DataRow(QuotaPeriod.Daily, "2026-11-28T23:59:59Z", "2026-11-29T00:00:00Z")]
    [DataRow(QuotaPeriod.Weekly, "2026-11-29T23:59:59Z", "2026-11-30T00:00:00Z")]
    [DataRow(QuotaPeriod.Monthly, "2026-11-30T23:59:59Z", "2026-12-01T00:00:00Z")]
    public async Task AUsedQuotaHoldsUntilItsPeriodEndsAndThenResets(QuotaPeriod period, string lastInstant, string reset)
    {
        var (service, store, clock) = Create(Limits(userQuota: AcquisitionQuota.Of(1, period)));
        Charge(store, Alice, Now);

        clock.UtcNow = DateTimeOffset.Parse(lastInstant, System.Globalization.CultureInfo.InvariantCulture);
        var refused = await CheckAsync(service, Alice);
        Assert.AreEqual(AcquisitionRestrictionCode.UserQuota, refused?.Code);
        Assert.AreEqual(DateTimeOffset.Parse(reset, System.Globalization.CultureInfo.InvariantCulture), refused!.ResetsAtUtc);

        clock.UtcNow = refused.ResetsAtUtc!.Value;
        Assert.IsNull(await CheckAsync(service, Alice));
    }

    [TestMethod]
    public async Task TheAccountOverrideBeatsTheDefaultAndInheritsWhatItDoesNotSet()
    {
        var (service, store, _) = Create(Limits(
            userQuota: AcquisitionQuota.Of(1, QuotaPeriod.Daily), userOutstanding: CapacityLimit.Of(1)));
        var own = new UserAcquisitionAllowance(Alice, Now);
        own.Set(AllowanceMode.Custom, 3, QuotaPeriod.Daily, AllowanceMode.Inherit, 0, null, Now);
        store.AddAllowance(own);
        Charge(store, Alice, Now);
        Charge(store, Bob, Now);

        Assert.IsNull(await CheckAsync(service, Alice), "Alice has her own quota of three.");
        Assert.AreEqual(AcquisitionRestrictionCode.UserQuota, (await CheckAsync(service, Bob))?.Code);

        store.Open.Add(Open(Alice));
        Assert.AreEqual(AcquisitionRestrictionCode.UserOutstanding, (await CheckAsync(service, Alice))?.Code,
            "The outstanding limit is still the default.");
    }

    [TestMethod]
    public async Task AnUnlimitedAccountStillObeysEveryHouseholdLimit()
    {
        var (service, store, _) = Create(Limits(
            globalQuota: AcquisitionQuota.Of(2, QuotaPeriod.Daily), globalOutstanding: CapacityLimit.Of(2),
            userQuota: AcquisitionQuota.Of(0, QuotaPeriod.Daily)));
        var unlimited = new UserAcquisitionAllowance(Alice, Now);
        unlimited.Set(AllowanceMode.Unlimited, 0, QuotaPeriod.Daily, AllowanceMode.Unlimited, 0, null, Now);
        store.AddAllowance(unlimited);

        Assert.IsNull(await CheckAsync(service, Alice, 2));
        Assert.AreEqual(AcquisitionRestrictionCode.GlobalQuota, (await CheckAsync(service, Alice, 3))?.Code);

        store.Open.Add(Open(Bob));
        store.Open.Add(Open(Bob));
        Assert.AreEqual(AcquisitionRestrictionCode.GlobalOutstanding, (await CheckAsync(service, Alice))?.Code);
    }

    [TestMethod]
    public async Task HouseholdRefusalsNeverStateHouseholdCounts()
    {
        var (service, store, _) = Create(Limits(globalOutstanding: CapacityLimit.Of(7)));
        for (var i = 0; i < 7; i++) store.Open.Add(Open(Bob));

        var refused = await CheckAsync(service, Alice);

        Assert.IsFalse(refused!.Message.Any(char.IsDigit), refused.Message);
    }

    [TestMethod]
    public async Task BothFormatsAreAdmittedTogetherOrNotAtAll()
    {
        var (service, store, _) = Create(Limits(userQuota: AcquisitionQuota.Of(2, QuotaPeriod.Daily)));
        Charge(store, Alice, Now);

        Assert.IsNotNull(await CheckAsync(service, Alice, 2));
        Assert.IsNull(await CheckAsync(service, Alice, 1));
    }

    [TestMethod]
    public async Task APauseRefusesNewWorkAndReopeningButNotAnEmptyDemand()
    {
        var (service, store, _) = Create(Limits());
        store.Settings!.SetAcceptNewRequests(false, null, Now);

        Assert.AreEqual(AcquisitionRestrictionCode.NewRequestsPaused, (await CheckAsync(service, Alice))?.Code);
        Assert.AreEqual(AcquisitionRestrictionCode.NewRequestsPaused,
            (await service.CheckAsync(new AdmissionDemand(Alice, 0, [Alice]), Alice, CancellationToken.None))?.Code);
        Assert.IsNull(await CheckAsync(service, Alice, 0), "Joining existing work asks for nothing new.");
    }

    [TestMethod]
    public async Task ReopeningUsesCapacityButNoQuota()
    {
        var (service, store, _) = Create(Limits(
            userQuota: AcquisitionQuota.Of(0, QuotaPeriod.Daily), userOutstanding: CapacityLimit.Of(1)));
        var demand = new AdmissionDemand(Alice, 0, [Alice]);

        Assert.IsNull(await service.CheckAsync(demand, Alice, CancellationToken.None));
        store.Open.Add(Open(Alice));
        Assert.AreEqual(AcquisitionRestrictionCode.UserOutstanding,
            (await service.CheckAsync(demand, Alice, CancellationToken.None))?.Code);
    }

    [TestMethod]
    public async Task WorkAwaitingASourceUsesNoCapacityUntilItIsResumed()
    {
        var (service, store, _) = Create(Limits(globalOutstanding: CapacityLimit.Of(1)));
        var request = new BookRequest(Alice, Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var format = request.Formats.Single();
        format.MarkAwaitingSource(Now);
        store.Open.Add(Open(Alice, awaiting: true, formatId: format.Id));

        Assert.IsNull(await CheckAsync(service, Bob), "The awaiting format leaves the place free.");

        store.Open.Add(Open(Bob));
        Assert.IsFalse(await service.TryResumeAsync(format, CancellationToken.None));
        Assert.IsNotNull(format.AwaitingSourceSinceUtc, "A deferral changes nothing.");
        CollectionAssert.AreEqual(new[] { format.Id },
            (await service.ListCapacityDeferredFormatIdsAsync(CancellationToken.None)).ToArray());

        store.Open.RemoveAt(1);
        Assert.IsTrue(await service.TryResumeAsync(format, CancellationToken.None));
        Assert.IsNull(format.AwaitingSourceSinceUtc);
        Assert.HasCount(0, store.Charges, "Resuming never charges quota.");
    }

    [TestMethod]
    public async Task ResumingIgnoresTheAcceptNewRequestsPause()
    {
        var (service, store, _) = Create(Limits());
        store.Settings!.SetAcceptNewRequests(false, null, Now);
        var request = new BookRequest(Alice, Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        request.Formats.Single().MarkAwaitingSource(Now);
        store.Open.Add(Open(Alice, awaiting: true, formatId: request.Formats.Single().Id));

        Assert.IsTrue(await service.TryResumeAsync(request.Formats.Single(), CancellationToken.None));
    }

    [TestMethod]
    public void AnAcquisitionCountsAgainstTheChargedAccountOnlyWhileItStillWantsIt()
    {
        OpenAcquisitionParticipant[] participants =
        [
            new(Alice, true, false, Now, null),
            new(Bob, true, false, Now.AddMinutes(1), null)
        ];
        var unit = new OpenAcquisition(Guid.NewGuid(), Guid.NewGuid(), Alice, RequestMediaType.Ebook,
            RequestStatus.PendingAcquisition, null, null, null, Bob, participants);
        Assert.AreEqual(Bob, unit.OwnerUserId);

        Assert.AreEqual(Alice, (unit with { ChargedUserId = null }).OwnerUserId, "Before the ledger: the earliest requester.");
        Assert.AreEqual(Bob, (unit with
        {
            ChargedUserId = Alice,
            Participants = [participants[0] with { WithdrawnAtUtc = Now }, participants[1]]
        }).OwnerUserId);
    }
}
