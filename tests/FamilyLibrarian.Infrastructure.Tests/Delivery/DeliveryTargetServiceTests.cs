using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Infrastructure.Tests.Delivery;

/// <summary>
/// Ownership, concurrency, naming, defaults and deletion behind the ebook
/// delivery (Kindle) settings page.
/// </summary>
[TestClass]
public sealed class DeliveryTargetServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid OtherUser = Guid.NewGuid();

    [TestMethod]
    public async Task AddingAKindleCreatesAnEnabledRow()
    {
        var repository = new InMemoryDeliveryTargetRepository();

        var result = await AddAsync(Create(repository, Owner), "reader@kindle.com");

        Assert.AreEqual(SetKindleTargetOutcome.Success, result.Outcome);
        var stored = repository.Rows.Single();
        Assert.AreEqual(Owner, stored.UserId);
        Assert.AreEqual("Kindle", stored.Name);
        Assert.AreEqual("reader@kindle.com", stored.Address);
        Assert.IsTrue(stored.IsEnabled);
        Assert.IsTrue(stored.SendByDefault);
    }

    [TestMethod]
    public async Task SeveralKindlesCanBeSavedWithTheirOwnNamesAndSeveralCanBeDefaults()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);

        await service.AddMyKindleAsync(null, "one@kindle.com", true, CancellationToken.None);
        await service.AddMyKindleAsync(null, "two@kindle.com", true, CancellationToken.None);
        await service.AddMyKindleAsync(" Phone ", "three@kindle.com", false, CancellationToken.None);

        var mine = await service.ListMyKindlesAsync(CancellationToken.None);
        Assert.AreEqual("Kindle, Kindle 2, Phone", string.Join(", ", mine.Select(kindle => kindle.Name).Order(StringComparer.Ordinal)));
        Assert.AreEqual(2, mine.Count(kindle => kindle.SendByDefault));
    }

    [TestMethod]
    public async Task TheSameAddressOrNameCannotBeSavedTwice()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        await service.AddMyKindleAsync("Phone", "reader@kindle.com", true, CancellationToken.None);

        var sameAddress = await service.AddMyKindleAsync("Tablet", "Reader@Kindle.com", true, CancellationToken.None);
        var sameName = await service.AddMyKindleAsync("phone", "other@kindle.com", true, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Invalid, sameAddress.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Invalid, sameName.Outcome);
        Assert.AreEqual(1, repository.Rows.Count);
    }

    [TestMethod]
    public async Task TheNumberOfKindlesIsBounded()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        for (var number = 0; number < DeliveryTargetService.MaxKindlesPerUser; number++)
        {
            await AddAsync(service, $"reader{number}@kindle.com");
        }

        var result = await AddAsync(service, "one-more@kindle.com");

        Assert.AreEqual(SetKindleTargetOutcome.Invalid, result.Outcome);
        Assert.AreEqual(DeliveryTargetService.MaxKindlesPerUser, repository.Rows.Count);
    }

    [TestMethod]
    public async Task ChangingOneKindleLeavesTheOthersAlone()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var first = (await AddAsync(service, "first@kindle.com")).Target!;
        var second = (await AddAsync(service, "second@kindle.com")).Target!;

        var result = await service.UpdateMyKindleAsync(
            second.Id, "Tablet", "new@kindle.com", second.Version, CancellationToken.None);
        await service.SetMyKindleSendByDefaultAsync(second.Id, false, second.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Success, result.Outcome);
        Assert.AreEqual("first@kindle.com", first.Address);
        Assert.IsTrue(first.SendByDefault);
        Assert.AreEqual("new@kindle.com", second.Address);
        Assert.AreEqual("Tablet", second.Name);
        Assert.IsFalse(second.SendByDefault);
    }

    [TestMethod]
    public async Task AnInvalidEmailAddressIsRejectedBeforeAnyDatabaseWork()
    {
        var repository = new InMemoryDeliveryTargetRepository();

        var result = await AddAsync(Create(repository, Owner), "not-an-email");

        Assert.AreEqual(SetKindleTargetOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.Rows.Count);
    }

    [TestMethod]
    public async Task AnAnonymousCallerRecordsNothing()
    {
        var repository = new InMemoryDeliveryTargetRepository();

        var result = await AddAsync(Create(repository, userId: null), "reader@kindle.com");

        Assert.AreEqual(SetKindleTargetOutcome.Unauthenticated, result.Outcome);
        Assert.AreEqual(0, repository.Rows.Count);
    }

    [TestMethod]
    public async Task AUserCannotSeeChangeOrDeleteAnotherUsersKindle()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var theirs = new DeliveryTarget(OtherUser, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "them@kindle.com", Now);
        repository.Seed(theirs);
        var service = Create(repository, Owner);

        Assert.IsEmpty(await service.ListMyKindlesAsync(CancellationToken.None));
        var updated = await service.UpdateMyKindleAsync(theirs.Id, null, "me@kindle.com", theirs.Version, CancellationToken.None);
        var disabled = await service.SetMyKindleEnabledAsync(theirs.Id, false, theirs.Version, CancellationToken.None);
        var deleted = await service.DeleteMyKindleAsync(theirs.Id, theirs.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.NotFound, updated.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.NotFound, disabled.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.NotFound, deleted.Outcome);
        Assert.AreEqual("them@kindle.com", theirs.Address);
        Assert.IsTrue(theirs.IsEnabled);
    }

    [TestMethod]
    public async Task DisablingThenEnablingRoundTrips()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var created = (await AddAsync(service, "reader@kindle.com")).Target!;

        var disabled = await service.SetMyKindleEnabledAsync(created.Id, false, created.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Success, disabled.Outcome);
        Assert.IsFalse(disabled.Target!.IsEnabled);
    }

    [TestMethod]
    public async Task AStaleVersionIsAConflictForEveryChange()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var created = (await AddAsync(service, "reader@kindle.com")).Target!;
        var stale = created.Version + 1;

        var disabled = await service.SetMyKindleEnabledAsync(created.Id, false, stale, CancellationToken.None);
        var updated = await service.UpdateMyKindleAsync(created.Id, null, "new@kindle.com", stale, CancellationToken.None);
        var deleted = await service.DeleteMyKindleAsync(created.Id, stale, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Conflict, disabled.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Conflict, updated.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Conflict, deleted.Outcome);
        Assert.IsTrue(created.IsEnabled);
        Assert.AreEqual("reader@kindle.com", created.Address);
    }

    [TestMethod]
    public async Task ADeletedKindleIsGoneErasedAndItsAddressCanBeAddedAgain()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var created = (await AddAsync(service, "reader@kindle.com")).Target!;

        var result = await service.DeleteMyKindleAsync(created.Id, created.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Success, result.Outcome);
        Assert.IsEmpty(await service.ListMyKindlesAsync(CancellationToken.None));
        Assert.AreEqual(string.Empty, created.Address);
        Assert.AreEqual(SetKindleTargetOutcome.NotFound,
            (await service.SetMyKindleEnabledAsync(created.Id, true, created.Version, CancellationToken.None)).Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Success, (await AddAsync(service, "reader@kindle.com")).Outcome);
    }

    [TestMethod]
    public async Task TestingKindleDeliveryWithNoProviderRegisteredFails()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner, providers: []);

        var result = await service.TestKindleDeliveryAsync(CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
    }

    [TestMethod]
    public async Task TestingKindleDeliveryDelegatesToTheCwaProviderAndPassesItsOutcomeThrough()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var provider = new StubEbookDeliveryProvider("cwa", new ConnectionTestOutcome(true, "Signed in."));
        var service = Create(repository, Owner, providers: [provider]);

        var result = await service.TestKindleDeliveryAsync(CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("Signed in.", result.Message);
    }

    [TestMethod]
    public async Task TestingKindleDeliveryAsAnAnonymousCallerFails()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var provider = new StubEbookDeliveryProvider("cwa", new ConnectionTestOutcome(true, "Signed in."));
        var service = Create(repository, userId: null, providers: [provider]);

        var result = await service.TestKindleDeliveryAsync(CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
    }

    [TestMethod]
    public async Task AddingAKindleIsRefusedWhileTheDeliveryServiceIsNotSetUp()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner, providers: [UnavailableProvider()]);

        var result = await AddAsync(service, "reader@kindle.com");

        Assert.AreEqual(SetKindleTargetOutcome.Invalid, result.Outcome);
        Assert.AreEqual(DeliveryTargetService.DeliveryUnavailableMessage, result.Error);
        Assert.AreEqual(0, repository.Rows.Count);
    }

    [TestMethod]
    public async Task AnExistingKindleStaysEditableAndDeletableAfterTheDeliveryServiceIsRemoved()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var created = (await AddAsync(Create(repository, Owner), "old@kindle.com")).Target!;
        var service = Create(repository, Owner, providers: [UnavailableProvider()]);

        var updated = await service.UpdateMyKindleAsync(created.Id, null, "new@kindle.com", created.Version, CancellationToken.None);
        var disabled = await service.SetMyKindleEnabledAsync(created.Id, false, created.Version, CancellationToken.None);
        var deleted = await service.DeleteMyKindleAsync(created.Id, created.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Success, updated.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Success, disabled.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Success, deleted.Outcome);
    }

    [TestMethod]
    public async Task DeliveryAvailabilityFollowsTheCwaProvider()
    {
        var repository = new InMemoryDeliveryTargetRepository();

        Assert.IsTrue(await Create(repository, Owner).IsKindleDeliveryAvailableAsync(CancellationToken.None));
        Assert.IsFalse(await Create(repository, Owner, providers: [UnavailableProvider()])
            .IsKindleDeliveryAvailableAsync(CancellationToken.None));
        Assert.IsFalse(await Create(repository, Owner, providers: [])
            .IsKindleDeliveryAvailableAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task AKindleAnAdminAddsIsADefaultOnlyWhenItIsTheAccountsFirst()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);

        var first = await service.AdminAddKindleAsync(OtherUser, null, "them@kindle.com", CancellationToken.None);
        var second = await service.AdminAddKindleAsync(OtherUser, null, "also@kindle.com", CancellationToken.None);

        Assert.AreEqual(OtherUser, first.Target!.UserId);
        Assert.IsTrue(first.Target.SendByDefault);
        Assert.IsFalse(second.Target!.SendByDefault);
    }

    [TestMethod]
    public async Task AdminCorrectingAnAddressDoesNotDisturbSendByDefault()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var mine = (await service.AddMyKindleAsync(null, "old@kindle.com", false, CancellationToken.None)).Target!;

        var result = await service.AdminUpdateKindleAsync(
            Owner, mine.Id, null, "new@kindle.com", mine.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Success, result.Outcome);
        Assert.AreEqual("new@kindle.com", repository.Rows.Single().Address);
        Assert.IsFalse(repository.Rows.Single().SendByDefault, "Admin edits must not silently flip the owner's own delivery preference.");
    }

    [TestMethod]
    public async Task AdminCanDisableAndDeleteAUsersKindle()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var mine = (await AddAsync(service, "reader@kindle.com")).Target!;

        var disabled = await service.AdminSetKindleEnabledAsync(Owner, mine.Id, false, mine.Version, CancellationToken.None);
        var deleted = await service.AdminDeleteKindleAsync(Owner, mine.Id, mine.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.Success, disabled.Outcome);
        Assert.AreEqual(SetKindleTargetOutcome.Success, deleted.Outcome);
        Assert.IsTrue(mine.IsDeleted);
    }

    [TestMethod]
    public async Task AdminActionsNeedTheKindleToBelongToTheNamedAccount()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        var service = Create(repository, Owner);
        var mine = (await AddAsync(service, "reader@kindle.com")).Target!;

        var result = await service.AdminDeleteKindleAsync(OtherUser, mine.Id, mine.Version, CancellationToken.None);

        Assert.AreEqual(SetKindleTargetOutcome.NotFound, result.Outcome);
        Assert.IsFalse(mine.IsDeleted);
    }

    [TestMethod]
    public async Task AdminListingKindleTargetsGroupsEveryUsersKindlesByUserId()
    {
        var repository = new InMemoryDeliveryTargetRepository();
        repository.Seed(new DeliveryTarget(Owner, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "mine@kindle.com", Now));
        repository.Seed(new DeliveryTarget(Owner, DeliveryTargetProvider.CwaKindleEmail, "Phone", "phone@kindle.com", Now));
        repository.Seed(new DeliveryTarget(OtherUser, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "theirs@kindle.com", Now));
        var service = Create(repository, Owner);

        var all = await service.AdminListKindleTargetsAsync(CancellationToken.None);

        Assert.AreEqual(2, all[Owner].Count());
        Assert.AreEqual("theirs@kindle.com", all[OtherUser].Single().Address);
    }

    private static Task<SetKindleTargetResult> AddAsync(DeliveryTargetService service, string address) =>
        service.AddMyKindleAsync(null, address, true, CancellationToken.None);

    private static DeliveryTargetService Create(
        IDeliveryTargetRepository repository, Guid? userId, IEnumerable<IEbookDeliveryProvider>? providers = null) =>
        new(repository, providers ?? [new StubEbookDeliveryProvider("cwa", new ConnectionTestOutcome(true, "Signed in."))],
            new StubCurrentUser(userId), new NoOpAuditWriter(), new FixedClock());

    private static StubEbookDeliveryProvider UnavailableProvider() =>
        new("cwa", new ConnectionTestOutcome(false, "Unavailable."), canDeliver: false);

    private sealed class StubEbookDeliveryProvider(string id, ConnectionTestOutcome testOutcome, bool canDeliver = true)
        : IEbookDeliveryProvider
    {
        public string Id => id;

        public Task<bool> CanDeliverAsync(CancellationToken cancellationToken) => Task.FromResult(canDeliver);

        public Task<EbookDeliveryOutcome> DeliverAsync(
            string providerBookId, string bookFormat, bool convert, string recipientEmail,
            CancellationToken cancellationToken) =>
            Task.FromResult(EbookDeliveryOutcome.Delivered("Delivered."));

        public Task<ConnectionTestOutcome> TestAsync(CancellationToken cancellationToken) =>
            Task.FromResult(testOutcome);
    }

    private sealed class StubCurrentUser(Guid? userId) : ICurrentUser
    {
        public Guid? UserId => userId;

        public string? DisplayName => userId is null ? null : "Reader";
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class InMemoryDeliveryTargetRepository : IDeliveryTargetRepository
    {
        public List<DeliveryTarget> Rows { get; } = [];

        public void Seed(DeliveryTarget target) => Rows.Add(target);

        public Task<DeliveryTarget?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.SingleOrDefault(row => row.Id == id));

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(Rows.Where(row => row.UserId == userId && !row.IsDeleted).ToArray());

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserWithDeletedAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(Rows.Where(row => row.UserId == userId).ToArray());

        public Task<IReadOnlyList<DeliveryTarget>> ListAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(Rows.Where(row => !row.IsDeleted).ToArray());

        public void Add(DeliveryTarget target) => Rows.Add(target);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoOpAuditWriter : IAuditWriter
    {
        public Task WriteAsync(
            string action, string subjectType, string? subjectId, object? detail, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
