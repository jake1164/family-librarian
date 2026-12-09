using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Requests;

/// <summary>
/// Duplicate detection, ownership, and the transitions a requester may make.
/// </summary>
[TestClass]
public sealed class BookRequestServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Reader = Guid.NewGuid();
    private static readonly Guid OtherReader = Guid.NewGuid();
    private static readonly Guid Work = Guid.NewGuid();

    [TestMethod]
    public async Task CreateAsyncStoresARequestForTheSignedInUser()
    {
        var repository = new InMemoryRequestRepository();
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook, RequestMediaType.Audiobook],
            "Please, for the trip.",
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        var stored = repository.Requests.Single();
        Assert.AreEqual(Reader, stored.UserId);
        Assert.AreEqual(Work, stored.WorkId);
        Assert.AreEqual(RequestStatus.PendingAcquisition, stored.Status);
        Assert.AreEqual(2, stored.Formats.Count);
        Assert.AreEqual("Please, for the trip.", stored.RequesterNote);
    }

    [TestMethod]
    public async Task CreateAsyncTakesTheUserWorkLockBeforeCheckingForDuplicates()
    {
        var repository = new InMemoryRequestRepository();
        var service = Create(repository, Reader);

        await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        // Without the lock, two simultaneous submissions would both read an empty
        // set and both insert.
        Assert.AreEqual(1, repository.ScopeCount);
    }

    [TestMethod]
    public async Task AnOverlappingFormatExtendsTheSharedRequest()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook, RequestMediaType.Audiobook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        Assert.AreEqual(2, repository.Requests.Single().Formats.Count);
        Assert.AreEqual(1, repository.Requests.Single().Participants.Count);
        Assert.AreEqual(1, repository.Requests.Count);
    }

    [TestMethod]
    public async Task ANewFormatExtendsTheSharedRequest()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Audiobook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        Assert.AreEqual(1, repository.Requests.Count);
        Assert.AreEqual(2, repository.Requests.Single().Formats.Count);
    }

    [TestMethod]
    public async Task AnOverrideWithoutVersionDetailsIsRejected()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: true,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(1, repository.Requests.Count);
    }

    [TestMethod]
    public async Task AClosedRequestDoesNotBlockANewOne()
    {
        var repository = new InMemoryRequestRepository();
        var closed = new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now);
        closed.TransitionTo(RequestStatus.Cancelled, Reader, null, Now.AddHours(1));
        repository.Seed(closed);
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
    }

    [TestMethod]
    public async Task AnotherUserJoinsTheSharedRequest()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(OtherReader, Work, [RequestMediaType.Ebook], null, Now));
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
    }

    [TestMethod]
    public async Task ARequestForAnUnknownWorkIsRefused()
    {
        var repository = new InMemoryRequestRepository { KnownWorkExists = false };
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.WorkNotFound, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task AnAnonymousCallerCreatesNothing()
    {
        var repository = new InMemoryRequestRepository();
        var service = Create(repository, userId: null);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Unauthenticated, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task ARequestWithNoFormatIsRefusedBeforeAnyDatabaseWork()
    {
        var repository = new InMemoryRequestRepository();
        var service = Create(repository, Reader);

        var result = await service.CreateAsync(
            Work,
            [],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.ScopeCount);
    }

    [TestMethod]
    public async Task ListMineReturnsOnlyTheCallersRequests()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        repository.Seed(new BookRequest(OtherReader, Work, [RequestMediaType.Ebook], null, Now));
        var service = Create(repository, Reader);

        var mine = await service.ListMineAsync(CancellationToken.None);

        Assert.AreEqual(1, mine.Count);
        Assert.IsTrue(repository.Requests.Single(request => request.Id == mine[0].Id).UserId == Reader);
    }

    [TestMethod]
    public async Task ARequesterCanCancelTheirOwnRequest()
    {
        var repository = new InMemoryRequestRepository();
        var request = new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now);
        repository.Seed(request);
        var service = Create(repository, Reader);

        var result = await service.TransitionAsync(
            request.Id,
            RequestStatus.Cancelled,
            "Changed my mind.",
            expectedVersion: null,
            CancellationToken.None);

        Assert.AreEqual(BookRequestCommandOutcome.Success, result.Outcome);
        Assert.AreEqual(RequestStatus.Cancelled, request.Status);
        Assert.AreEqual("All requesters withdrew their interest.", request.StatusHistory.Last().Reason);
    }

    [TestMethod]
    public async Task AUserCannotChangeAnotherUsersRequestAndIsToldItDoesNotExist()
    {
        var repository = new InMemoryRequestRepository();
        var request = new BookRequest(OtherReader, Work, [RequestMediaType.Ebook], null, Now);
        repository.Seed(request);
        var service = Create(repository, Reader);

        var result = await service.TransitionAsync(
            request.Id,
            RequestStatus.Cancelled,
            null,
            expectedVersion: null,
            CancellationToken.None);

        // NotFound rather than Forbidden: answering "forbidden" would confirm that
        // someone else's request exists.
        Assert.AreEqual(BookRequestCommandOutcome.NotFound, result.Outcome);
        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status);
    }

    [TestMethod]
    [DataRow(RequestStatus.NeedsReview)]
    [DataRow(RequestStatus.NotAvailable)]
    public async Task ARequesterCannotDriveAnAdministrativeStatus(RequestStatus status)
    {
        var repository = new InMemoryRequestRepository();
        var request = new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now);
        repository.Seed(request);
        var service = Create(repository, Reader);

        var result = await service.TransitionAsync(
            request.Id,
            status,
            null,
            expectedVersion: null,
            CancellationToken.None);

        Assert.AreEqual(BookRequestCommandOutcome.Invalid, result.Outcome);
        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status);
    }

    [TestMethod]
    public async Task ATransitionThatTheMatrixForbidsIsRefused()
    {
        var repository = new InMemoryRequestRepository();
        var request = new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now);
        request.TransitionTo(RequestStatus.Cancelled, Reader, null, Now.AddHours(1));
        repository.Seed(request);
        var service = Create(repository, Reader);

        // Cancelled -> Cancelled is not a move.
        var result = await service.TransitionAsync(
            request.Id,
            RequestStatus.Cancelled,
            null,
            expectedVersion: null,
            CancellationToken.None);

        Assert.AreEqual(BookRequestCommandOutcome.Invalid, result.Outcome);
        Assert.IsNotNull(result.Error);
    }

    [TestMethod]
    public async Task ARequestForAFormatThatIsNotReadyIsRejected()
    {
        var repository = new InMemoryRequestRepository();
        var readiness = new StubFormatReadinessService().NotReady(RequestMediaType.Ebook);
        var service = Create(repository, Reader, readiness);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "Ebook");
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task AMixedFormatRequestIsRejectedWhenAnyFormatIsNotReady()
    {
        var repository = new InMemoryRequestRepository();
        var readiness = new StubFormatReadinessService().NotReady(RequestMediaType.Audiobook);
        var service = Create(repository, Reader, readiness);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook, RequestMediaType.Audiobook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task AnOwnedFormatWarnsInsteadOfCreatingARequest()
    {
        var repository = new InMemoryRequestRepository();
        var link = new Uri("https://cwa.example.test/book/42");
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa", link);
        var service = Create(repository, Reader, fulfillment: fulfillment);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.OwnedWarning, result.Outcome);
        var owned = result.OwnedFormats.Single();
        Assert.AreEqual(RequestMediaType.Ebook, owned.MediaType);
        Assert.AreEqual("cwa", owned.ProviderId);
        Assert.AreEqual(link, owned.ExternalActionUri);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task AnOwnedOverrideWithoutVersionDetailsIsRejected()
    {
        var repository = new InMemoryRequestRepository();
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa");
        var service = Create(repository, Reader, fulfillment: fulfillment);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: true,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task AnUnrequestedFormatBeingOwnedDoesNotBlock()
    {
        var repository = new InMemoryRequestRepository();
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa");
        var service = Create(repository, Reader, fulfillment: fulfillment);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Audiobook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
    }

    [TestMethod]
    public async Task OwnershipIsCheckedWithinTheWorkScope()
    {
        var repository = new InMemoryRequestRepository();
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa");
        var service = Create(repository, Reader, fulfillment: fulfillment);

        await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        // Resolve shared intent and ownership under the same Work scope.
        Assert.AreEqual(1, repository.ScopeCount);
    }

    [TestMethod]
    public async Task ExistingInterestIsJoinedWithoutStartingAnotherAcquisition()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa");
        var service = Create(repository, Reader, fulfillment: fulfillment);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        Assert.AreEqual(1, repository.Requests.Count);
        Assert.AreEqual(1, repository.ScopeCount);
    }

    [TestMethod]
    public async Task OwnershipConfirmationAloneCannotCreateAnException()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa");
        var service = Create(repository, Reader, fulfillment: fulfillment);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: true,
            CancellationToken.None);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task AnExplicitLanguageExceptionEntersManualReview()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var fulfillment = new StubFulfillmentOptionsService().Owned(RequestMediaType.Ebook, "cwa");
        var service = Create(repository, Reader, fulfillment: fulfillment);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: true,
            confirmOwned: true,
            CancellationToken.None, "Language", "Spanish translation");

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        Assert.AreEqual(2, repository.Requests.Count);
        Assert.AreEqual(RequestStatus.NeedsReview, repository.Requests.Last().Status);
        Assert.IsTrue(repository.Requests.Last().RequiresManualFulfillment);
    }

    [TestMethod]
    public async Task CreateAsyncWithAnEnabledDeliveryTargetRecordsItOnTheParticipant()
    {
        var repository = new InMemoryRequestRepository();
        var deliveryTargets = new FakeDeliveryTargetRepository();
        var target = new DeliveryTarget(Reader, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", Now);
        deliveryTargets.Seed(target);
        var service = Create(repository, Reader, deliveryTargets: deliveryTargets);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None,
            deliveryTargetIds: [target.Id]);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        Assert.AreEqual(target.Id, result.Request!.DeliveryTargetIds!.Single());
        var participant = repository.Requests.Single().Participants.Single();
        Assert.AreEqual(target.Id, participant.DeliveryTargets.Single().DeliveryTargetId);
    }

    [TestMethod]
    public async Task CreateAsyncRejectsADeliveryTargetWithoutTheEbookFormat()
    {
        var repository = new InMemoryRequestRepository();
        var deliveryTargets = new FakeDeliveryTargetRepository();
        var target = new DeliveryTarget(Reader, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", Now);
        deliveryTargets.Seed(target);
        var service = Create(repository, Reader, deliveryTargets: deliveryTargets);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Audiobook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None,
            deliveryTargetIds: [target.Id]);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task CreateAsyncRejectsAnotherUsersDeliveryTarget()
    {
        var repository = new InMemoryRequestRepository();
        var deliveryTargets = new FakeDeliveryTargetRepository();
        var theirs = new DeliveryTarget(OtherReader, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "them@kindle.com", Now);
        deliveryTargets.Seed(theirs);
        var service = Create(repository, Reader, deliveryTargets: deliveryTargets);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None,
            deliveryTargetIds: [theirs.Id]);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task CreateAsyncRejectsADisabledDeliveryTarget()
    {
        var repository = new InMemoryRequestRepository();
        var deliveryTargets = new FakeDeliveryTargetRepository();
        var target = new DeliveryTarget(Reader, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", Now);
        target.SetEnabled(false, Now);
        deliveryTargets.Seed(target);
        var service = Create(repository, Reader, deliveryTargets: deliveryTargets);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None,
            deliveryTargetIds: [target.Id]);

        Assert.AreEqual(CreateBookRequestOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, repository.Requests.Count);
    }

    [TestMethod]
    public async Task JoiningASharedRequestCanAddDeliveryIntentTooWithoutDisturbingTheOriginalRequester()
    {
        var repository = new InMemoryRequestRepository();
        repository.Seed(new BookRequest(Reader, Work, [RequestMediaType.Ebook], null, Now));
        var deliveryTargets = new FakeDeliveryTargetRepository();
        var target = new DeliveryTarget(OtherReader, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "other@kindle.com", Now);
        deliveryTargets.Seed(target);
        var service = Create(repository, OtherReader, deliveryTargets: deliveryTargets);

        var result = await service.CreateAsync(
            Work,
            [RequestMediaType.Ebook],
            null,
            confirmDuplicate: false,
            confirmOwned: false,
            CancellationToken.None,
            deliveryTargetIds: [target.Id]);

        Assert.AreEqual(CreateBookRequestOutcome.Created, result.Outcome);
        Assert.AreEqual(1, repository.Requests.Count);
        var shared = repository.Requests.Single();
        Assert.IsEmpty(shared.Participants.Single(participant => participant.UserId == Reader).DeliveryTargets);
        Assert.AreEqual(target.Id, shared.Participants.Single(participant => participant.UserId == OtherReader).DeliveryTargets.Single().DeliveryTargetId);
    }

    [TestMethod]
    public void OnlyWithdrawalAndSafeRejoinAreOfferedToARequester()
    {
        CollectionAssert.AreEqual(
            new[] { RequestStatus.Cancelled },
            BookRequestService.RequesterTransitionsFrom(RequestStatus.PendingAcquisition).ToArray());

        CollectionAssert.AreEqual(
            new[] { RequestStatus.PendingAcquisition },
            BookRequestService.RequesterTransitionsFrom(RequestStatus.Cancelled).ToArray());
    }

    private static BookRequestService Create(
        IRequestRepository repository,
        Guid? userId,
        IFormatReadinessService? readiness = null,
        IWorkFulfillmentOptionsService? fulfillment = null,
        IDeliveryTargetRepository? deliveryTargets = null) =>
        new(
            repository,
            new StubCurrentUser(userId),
            new FixedClock(),
            new NullAuditWriter(),
            new NotificationService(new NullNotificationRepository(), new StubCurrentUser(userId), new FixedClock()),
            new OutboundCommunicationService(new NullOutboundCommunicationStore(), new FixedClock()),
            readiness ?? new StubFormatReadinessService(),
            fulfillment ?? new StubFulfillmentOptionsService(),
            deliveryTargets ?? new FakeDeliveryTargetRepository(),
            new FamilyLibrarian.Application.Admission.AcquisitionAdmissionService(
                new Admission.FakeAcquisitionLimitStore(), new FixedClock()));

    private sealed class StubCurrentUser(Guid? userId) : ICurrentUser
    {
        public Guid? UserId => userId;

        public string? DisplayName => userId is null ? null : "Reader";
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    /// <summary>Ready for every format unless told otherwise, so existing tests need no changes.</summary>
    private sealed class StubFormatReadinessService : IFormatReadinessService
    {
        public Task<bool> IsOfferedAsync(RequestMediaType mediaType, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        private readonly HashSet<RequestMediaType> notReady = [];

        public StubFormatReadinessService NotReady(RequestMediaType mediaType)
        {
            notReady.Add(mediaType);
            return this;
        }

        public Task<FormatReadiness> CheckAsync(RequestMediaType mediaType, CancellationToken cancellationToken) =>
            Task.FromResult(notReady.Contains(mediaType)
                ? FormatReadiness.NotReady($"{mediaType} is not ready in this test.")
                : FormatReadiness.Ready);
    }

    /// <summary>Nothing owned for any format unless told otherwise, so existing tests need no changes.</summary>
    private sealed class StubFulfillmentOptionsService : IWorkFulfillmentOptionsService
    {
        private readonly Dictionary<RequestMediaType, FulfillmentOption> owned = [];

        public StubFulfillmentOptionsService Owned(RequestMediaType mediaType, string providerId, Uri? externalActionUri = null)
        {
            owned[mediaType] = new FulfillmentOption(
                ProviderId: providerId,
                ProviderResultId: "test-result",
                WorkId: Work,
                EditionId: null,
                MediaType: mediaType,
                OptionKind: OptionKind.Owned,
                AcquisitionMethod: AcquisitionMethod.OwnedImport,
                Format: null,
                Language: null,
                Quality: null,
                Availability: null,
                Cost: null,
                Currency: null,
                LicenseOrUsageStatus: null,
                DrmStatus: null,
                ExternalActionUri: externalActionUri,
                ProviderData: null);
            return this;
        }

        public Task<IReadOnlyList<FulfillmentOption>> GetOptionsAsync(
            Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken) =>
            throw new NotSupportedException(
                "Request creation must use GetOwnedOptionsAsync; the full lookup queries every provider and makes a submit slow.");

        public Task<IReadOnlyList<FulfillmentOption>> GetOwnedOptionsAsync(
            Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FulfillmentOption>>(
                owned.TryGetValue(mediaType, out var option) ? [option] : []);
    }

    private sealed class NullAuditWriter : IAuditWriter
    {
        public Task WriteAsync(
            string action,
            string subjectType,
            string? subjectId,
            object? detail,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Notifications are not what these tests are about; every call is a no-op.</summary>
    private sealed class NullNotificationRepository : INotificationRepository
    {
        public Task<NotificationEvent?> FindLatestAsync(
            NotificationAudience audience,
            Guid? recipientUserId,
            string category,
            string? subjectType,
            string? subjectId,
            CancellationToken cancellationToken) =>
            Task.FromResult<NotificationEvent?>(null);

        public Task AddAsync(NotificationEvent notification, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<NotificationReceipt>> ListReceiptsAsync(
            Guid notificationEventId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotificationReceipt>>([]);

        public Task RemoveReceiptsAsync(IReadOnlyList<NotificationReceipt> receipts, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<(NotificationEvent Event, NotificationReceipt? Receipt)>> ListForViewerAsync(
            Guid userId, bool isAdmin, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<(NotificationEvent Event, NotificationReceipt? Receipt)>>([]);

        public Task<NotificationReceipt?> FindReceiptAsync(
            Guid notificationEventId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<NotificationReceipt?>(null);

        public Task AddReceiptAsync(NotificationReceipt receipt, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Outbound communications are not what these tests are about; every call is a no-op.</summary>
    private sealed class NullOutboundCommunicationStore : IOutboundCommunicationStore
    {
        public Task EnqueueAsync(OutboundCommunication communication, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<OutboundCommunication>> GetUnprocessedBatchAsync(
            int maxCount, IReadOnlyCollection<Guid> heldRecipientUserIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboundCommunication>>([]);

        public Task<OutboundCommunication?> FindMostRecentByTypeAsync(
            Guid recipientUserId, string communicationType, CancellationToken cancellationToken) =>
            Task.FromResult<OutboundCommunication?>(null);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class InMemoryRequestRepository : IRequestRepository
    {
        public List<BookRequest> Requests { get; } = [];

        public int ScopeCount { get; private set; }

        public bool KnownWorkExists { get; init; } = true;

        public void Seed(BookRequest request) => Requests.Add(request);

        public Task<bool> WorkExistsAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult(KnownWorkExists);

        public Task<IReadOnlyList<BookRequest>> GetActiveRequestsForWorkAsync(
            Guid userId,
            Guid workId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BookRequest>>(Requests
                .Where(request => request.WorkId == workId &&
                    request.IsActive)
                .ToArray());

        public Task<BookRequest?> FindOwnedRequestAsync(
            Guid requestId,
            Guid userId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Requests.SingleOrDefault(request =>
                request.Id == requestId && request.Participants.Any(participant => participant.UserId == userId)));

        public Task<IReadOnlyList<BookRequestView>> ListForUserAsync(
            Guid userId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BookRequestView>>(Requests
                .Where(request => request.Participants.Any(participant => participant.UserId == userId))
                .Select(request => ToView(request, userId))
                .ToArray());

        public Task<BookRequestView?> FindViewAsync(
            Guid requestId,
            Guid userId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Requests
                .Where(request => request.Id == requestId && request.Participants.Any(participant => participant.UserId == userId))
                .Select(request => ToView(request, userId))
                .SingleOrDefault());

        public Task<IReadOnlyList<AdminBookRequestView>> ListForAdminAsync(
            RequestStatus? status,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AdminBookRequestView>>([]);

        public Task<BookRequest?> FindRequestForAdminAsync(
            Guid requestId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Requests.SingleOrDefault(request => request.Id == requestId));

        public Task<AdminBookRequestView?> FindAdminViewAsync(
            Guid requestId,
            CancellationToken cancellationToken) =>
            Task.FromResult<AdminBookRequestView?>(null);

        public void AddRequest(BookRequest request) => Requests.Add(request);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TResult> InCreateRequestScopeAsync<TResult>(
            Guid userId,
            Guid workId,
            Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ScopeCount++;
            return operation(cancellationToken);
        }

        private static BookRequestView ToView(BookRequest request, Guid userId) => new(
            request.Id,
            request.WorkId,
            "A Wrinkle in Time",
            ["Madeleine L'Engle"],
            null,
            request.Status,
            request.Formats
                .Select(format => new RequestFormatView(format.Id, format.MediaType, format.Status))
                .ToArray(),
            request.RequesterNote,
            request.AdminNote,
            request.RequestedAtUtc,
            request.StatusChangedAtUtc,
            request.Version,
            DeliveryTargetIds: request.Participants
                .Where(participant => participant.UserId == userId)
                .SelectMany(participant => participant.DeliveryTargets)
                .Select(link => link.DeliveryTargetId)
                .ToArray());
    }

    private sealed class FakeDeliveryTargetRepository : IDeliveryTargetRepository
    {
        private readonly List<DeliveryTarget> _targets = [];

        public void Seed(DeliveryTarget target) => _targets.Add(target);

        public Task<DeliveryTarget?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(_targets.SingleOrDefault(target => target.Id == id));

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(_targets.Where(target => target.UserId == userId && !target.IsDeleted).ToArray());

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserWithDeletedAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(_targets.Where(target => target.UserId == userId).ToArray());

        public Task<IReadOnlyList<DeliveryTarget>> ListAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(_targets.ToArray());

        public void Add(DeliveryTarget target) => _targets.Add(target);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
