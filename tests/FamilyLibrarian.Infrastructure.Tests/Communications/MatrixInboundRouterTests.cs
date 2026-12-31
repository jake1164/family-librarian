using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Infrastructure.Tests.Conversation;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Notifications;

namespace FamilyLibrarian.Infrastructure.Tests.Communications;

/// <summary>
/// COMM-1 §D: the inbound router's verification-code and yes/no promptable
/// handling. <see cref="DeliveryAttemptService"/> is real (not faked) for the
/// yes/no cases so the idempotency guarantee (§E) is exercised through the
/// same code path production uses, not re-asserted against a mock.
/// </summary>
[TestClass]
public sealed class MatrixInboundRouterTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid UserId = Guid.NewGuid();

    [TestMethod]
    public async Task AMessageFromAnUnknownRoomIsIgnored()
    {
        var context = new TestContext();
        context.ConfigureMatrix();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage("!unknown:example.test", "@someone:example.test", "yes"), CancellationToken.None);

        Assert.IsNull(context.MatrixClient.LastReply);
    }

    [TestMethod]
    public async Task TheCorrectVerificationCodeVerifiesTheLink()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedPendingDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, destination.VerificationCode!),
            CancellationToken.None);

        Assert.IsTrue(destination.IsVerified);
        StringAssert.Contains(context.MatrixClient.LastReply, "connected");
    }

    [TestMethod]
    public async Task SomeoneStillConnectingIsToldAnEncryptedMessageCannotBeRead()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedPendingDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, "@stranger:example.test", string.Empty, IsEncrypted: true),
            CancellationToken.None);
        Assert.IsNull(context.MatrixClient.LastReply, "Only the account being connected is answered.");

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, string.Empty, IsEncrypted: true),
            CancellationToken.None);

        StringAssert.Contains(context.MatrixClient.LastReply, "can't read encrypted messages");
        Assert.IsFalse(destination.IsVerified);
    }

    [TestMethod]
    public async Task AWrongVerificationCodeDoesNotVerifyTheLink()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedPendingDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "000000"), CancellationToken.None);

        Assert.IsFalse(destination.IsVerified);
        StringAssert.Contains(context.MatrixClient.LastReply, "didn't match");
    }

    [TestMethod]
    public async Task AYesReplyConfirmsTheMostRecentDeliveryConfirmationAsk()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();
        var attempt = context.SeedSubmittedAttempt();
        context.SeedConfirmationAsk(attempt.Id);

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "yes"), CancellationToken.None);

        Assert.AreEqual(DeliveryConfirmationStatus.Confirmed, attempt.ConfirmationStatus);
        StringAssert.Contains(context.MatrixClient.LastReply, "delivered");
    }

    [TestMethod]
    public async Task ANoReplyReportsTheAttemptMissing()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();
        var attempt = context.SeedSubmittedAttempt();
        context.SeedConfirmationAsk(attempt.Id);

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "no"), CancellationToken.None);

        Assert.AreEqual(DeliveryConfirmationStatus.ReportedMissing, attempt.ConfirmationStatus);
        StringAssert.Contains(context.MatrixClient.LastReply, "retry");
    }

    /// <summary>
    /// COMM-1 §E: replying twice -- here, twice over Matrix; the same guard
    /// covers a Matrix reply after an earlier web confirmation, since both
    /// paths funnel through <c>DeliveryAttemptService</c>'s own
    /// <see cref="DeliveryAttemptStatus.Submitted"/> guard -- must not error
    /// or double-apply. <c>DeliveryAttempt.ConfirmReceived</c> is documented
    /// as idempotent by design ("tracks the user's current answer, not a
    /// one-shot event"), so a second identical reply is expected to succeed
    /// again, not to be rejected.
    /// </summary>
    [TestMethod]
    public async Task ReplyingTwiceIsANoOpNotAnError()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();
        var attempt = context.SeedSubmittedAttempt();
        context.SeedConfirmationAsk(attempt.Id);

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "yes"), CancellationToken.None);
        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "yes"), CancellationToken.None);

        Assert.AreEqual(DeliveryConfirmationStatus.Confirmed, attempt.ConfirmationStatus);
        StringAssert.Contains(context.MatrixClient.LastReply, "delivered");
    }

    /// <summary>A yes/no reply with no outstanding ask at all -- e.g. nothing was ever sent, or the link is new.</summary>
    [TestMethod]
    public async Task AYesReplyWithNothingOutstandingGetsAPointerInsteadOfAnError()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "yes"), CancellationToken.None);

        StringAssert.Contains(context.MatrixClient.LastReply, "nothing waiting");
    }

    [TestMethod]
    public async Task AnUnrecognizedReplyGetsAGenericPointer()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "what book?"), CancellationToken.None);

        StringAssert.Contains(context.MatrixClient.LastReply, "didn't understand");
    }

    private static readonly string[] OnSendOff = ["typing:on", "send", "typing:off"];
    private static readonly string[] OnOff = ["typing:on", "typing:off"];
    private static readonly string[] SendOnly = ["send"];

    // ---- typing indicator while a chat answer is prepared ---------------------------------------------------------------

    private sealed class FakeTurnExecutor(Func<Task<ConversationTurnResult?>> run) : IConversationTurnExecutor
    {
        public Task<ConversationTurnResult?> RunMatrixTurnAsync(MatrixInboundMessage message, string text, CancellationToken cancellationToken) => run();

        public int Photos { get; private set; }

        public Task<ConversationTurnResult?> RunMatrixPhotoAsync(
            MatrixInboundMessage message, Func<CancellationToken, Task<byte[]?>> fetch, CancellationToken cancellationToken)
        {
            Photos++;
            return run();
        }

        /// <summary>What the room link and account look like when the router asks again after the turn.</summary>
        public bool StillAuthorized { get; set; } = true;

        public int Rechecks { get; private set; }

        public List<ConversationEventKey> Delivered { get; } = [];

        public Task<bool> StillAuthorizedAsync(MatrixInboundMessage message, CancellationToken cancellationToken)
        {
            Rechecks++;
            return Task.FromResult(StillAuthorized);
        }

        public Task MarkDeliveredAsync(ConversationEventKey key, CancellationToken cancellationToken)
        {
            Delivered.Add(key);
            return Task.CompletedTask;
        }
    }

    private static ConversationTurnResult Answer(string text) =>
        new(ConversationReply.Of(ConversationReplyKind.Text, text), Replayed: false, DeliveryPending: false, EventKey: null);

    private static TestContext ChatContext(Func<Task<ConversationTurnResult?>> run, out UserMatrixDestination destination)
    {
        var context = new TestContext(
            new FakeTurnExecutor(run),
            new ConversationOptions { Enabled = true, MatrixEnabled = true });
        context.ConfigureMatrix();
        destination = context.SeedVerifiedDestination();
        return context;
    }

    [TestMethod]
    public async Task TheTypingIndicatorIsShownWhileAChatAnswerIsPreparedAndClearedAfterTheReply()
    {
        var context = ChatContext(() => Task.FromResult<ConversationTurnResult?>(Answer("Here you go.")), out var destination);

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "help", EventId: "$e1"), CancellationToken.None);

        CollectionAssert.AreEqual(OnSendOff, context.MatrixClient.Log.ToArray());
        Assert.AreEqual("Here you go.", context.MatrixClient.LastReply);
    }

    private static MatrixInboundMessage Photo(UserMatrixDestination destination, string written = "", string? sender = null) =>
        new(destination.RoomId!, sender ?? destination.MatrixUserId!, written, EventId: "$p1",
            Image: new MatrixInboundImage(MatrixMediaUri.TryParse("mxc://example.test/abc")));

    [TestMethod]
    [DataRow("yes")]
    [DataRow("no")]
    [DataRow("fallback")]
    [DataRow("take")]
    public async Task WhatIsWrittenWithAPhotoNeverAnswersAQuestionTheBotAsked(string written)
    {
        var (context, executor, destination) = Rechecked(Answer("I found these."));

        await context.Router.HandleMessageAsync(Photo(destination, written), CancellationToken.None);

        Assert.AreEqual(1, executor.Photos);
        Assert.AreEqual("I found these.", context.MatrixClient.LastReply);
        CollectionAssert.AreEqual(OnSendOff, context.MatrixClient.Log.ToArray());
    }

    [TestMethod]
    public async Task APhotoFromSomeoneElseOrBeforeConnectingIsIgnored()
    {
        var (context, executor, destination) = Rechecked(Answer("I found these."));
        await context.Router.HandleMessageAsync(Photo(destination, sender: "@stranger:example.test"), CancellationToken.None);
        Assert.AreEqual(0, executor.Photos);
        Assert.IsNull(context.MatrixClient.LastReply);

        var connecting = new TestContext();
        connecting.ConfigureMatrix();
        var pending = connecting.SeedPendingDestination();
        await connecting.Router.HandleMessageAsync(Photo(pending, pending.VerificationCode!), CancellationToken.None);
        Assert.IsFalse(pending.IsVerified, "A code written on a photo is not a reply to the code request.");
        Assert.IsNull(connecting.MatrixClient.LastReply);
    }

    [TestMethod]
    public async Task WithChatOffAPhotoGetsAPlainReply()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();

        await context.Router.HandleMessageAsync(Photo(destination), CancellationToken.None);

        StringAssert.Contains(context.MatrixClient.LastReply, "can't look up photos here");
    }

    private static readonly Guid SavedWork = Guid.Parse("4b0c6f1e-2f3a-4d5b-9c8d-7e6f5a4b3c2d");

    private static ConversationTurnResult SavedAnswer() =>
        new(
            new ConversationReply(
                ConversationReplyKind.Answer, "Book 1 of The Lantern Road is:\n1. Lanterns at Dawn", [], [], [],
                Answers: [new ConversationAnswerCard("answer", "Book 1 of The Lantern Road is:",
                    [new ConversationAnswerCardLine("Lanterns at Dawn", "Mara Quill", ["book 1"], $"/works/{SavedWork:D}")], [], [])]),
            Replayed: false, DeliveryPending: false, EventKey: null);

    [TestMethod]
    [DataRow("https://fl.example.test", "https://fl.example.test/works/4b0c6f1e-2f3a-4d5b-9c8d-7e6f5a4b3c2d")]
    [DataRow(null, null)]
    public async Task AChatAnswerAboutASavedRecordLinksToItOnlyWhenTheDeploymentHasATrustedOrigin(string? origin, string? expectedLink)
    {
        var context = new TestContext(
            new FakeTurnExecutor(() => Task.FromResult<ConversationTurnResult?>(SavedAnswer())),
            new ConversationOptions { Enabled = true, MatrixEnabled = true },
            new ProviderInteractionAlertOptions { PublicOrigin = origin });
        context.ConfigureMatrix();
        var destination = context.SeedVerifiedDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "1", EventId: "$e1"), CancellationToken.None);

        StringAssert.StartsWith(context.MatrixClient.LastReply, "Book 1 of The Lantern Road is:\n1. Lanterns at Dawn");
        if (expectedLink is null)
        {
            Assert.DoesNotContain("http", context.MatrixClient.LastReply!, "Without a configured origin the reply carries no address.");
        }
        else
        {
            Assert.AreEqual("Open in Family Librarian: " + expectedLink, context.MatrixClient.LastReply!.Split('\n')[^1]);
        }
    }

    private static (TestContext Context, FakeTurnExecutor Executor, UserMatrixDestination Destination) Rechecked(ConversationTurnResult result)
    {
        var executor = new FakeTurnExecutor(() => Task.FromResult<ConversationTurnResult?>(result));
        var context = new TestContext(executor, new ConversationOptions { Enabled = true, MatrixEnabled = true });
        context.ConfigureMatrix();
        return (context, executor, context.SeedVerifiedDestination());
    }

    private static readonly ConversationEventKey RecordedEvent = new(ConversationTransports.Matrix, "!room:example.test", "$e1");

    [TestMethod]
    public async Task AReplyIsNotSentIntoTheRoomWhenTheLinkOrAccountIsGoneAfterTheTurn()
    {
        var (context, executor, destination) = Rechecked(
            new ConversationTurnResult(ConversationReply.Of(ConversationReplyKind.Text, "Requested."), Replayed: false, DeliveryPending: true, RecordedEvent));
        executor.StillAuthorized = false;

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "request 1 audiobook", EventId: "$e1"), CancellationToken.None);

        Assert.AreEqual(1, executor.Rechecks, "The room, sender and account are read again after the awaited turn.");
        CollectionAssert.AreEqual(OnOff, context.MatrixClient.Log.ToArray(), "Nothing is sent; only the typing indicator is cleared.");
        Assert.IsEmpty(executor.Delivered, "A reply that was not sent is not recorded as delivered.");
    }

    [TestMethod]
    public async Task AReplayedReplyIsCheckedAgainBeforeItIsSentAgain()
    {
        var (context, executor, destination) = Rechecked(
            new ConversationTurnResult(ConversationReply.Of(ConversationReplyKind.Text, "Requested."), Replayed: true, DeliveryPending: true, RecordedEvent));
        executor.StillAuthorized = false;

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "request 1 audiobook", EventId: "$e1"), CancellationToken.None);

        Assert.AreEqual(1, executor.Rechecks);
        CollectionAssert.DoesNotContain(context.MatrixClient.Log.ToArray(), "send");

        executor.StillAuthorized = true;
        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "request 1 audiobook", EventId: "$e1"), CancellationToken.None);

        CollectionAssert.Contains(context.MatrixClient.Log.ToArray(), "send");
        Assert.HasCount(1, executor.Delivered, "Once the check passes, the reply is sent and recorded.");
    }

    [TestMethod]
    public async Task TheTypingIndicatorIsClearedEvenWhenTheTurnFails()
    {
        var context = ChatContext(() => throw new InvalidOperationException("boom"), out var destination);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "help", EventId: "$e1"), CancellationToken.None));

        CollectionAssert.AreEqual(OnOff, context.MatrixClient.Log.ToArray());
    }

    [TestMethod]
    public async Task AFailingTypingIndicatorNeverStopsTheAnswer()
    {
        var context = ChatContext(() => Task.FromResult<ConversationTurnResult?>(Answer("Still answered.")), out var destination);
        context.MatrixClient.TypingThrows = true;

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "help", EventId: "$e1"), CancellationToken.None);

        Assert.AreEqual("Still answered.", context.MatrixClient.LastReply);
    }

    [TestMethod]
    public async Task NoTypingIndicatorIsShownForMessagesThatAreNotChat()
    {
        var context = new TestContext();
        context.ConfigureMatrix();
        var destination = context.SeedPendingDestination();

        await context.Router.HandleMessageAsync(
            new MatrixInboundMessage(destination.RoomId!, destination.MatrixUserId!, "000000"), CancellationToken.None);

        CollectionAssert.AreEqual(SendOnly, context.MatrixClient.Log.ToArray());
    }

    private sealed class TestContext
    {
        public FakeMatrixSettingsStore SettingsStore { get; } = new();
        public InMemoryUserMatrixDestinationStore DestinationStore { get; } = new();
        public FakeOutboundCommunicationStore CommunicationStore { get; } = new();
        public InMemoryDeliveryAttemptRepository DeliveryAttempts { get; } = new();
        public FakeMatrixClient MatrixClient { get; } = new();
        public MatrixInboundRouter Router { get; }

        public TestContext(
            IConversationTurnExecutor? conversation = null, ConversationOptions? conversationOptions = null,
            ProviderInteractionAlertOptions? interactionOptions = null)
        {
            var clock = new FixedClock();
            var currentUser = new StubCurrentUser();
            var notifications = new NotificationService(new NullNotificationRepository(), currentUser, clock);
            var outboundCommunications = new OutboundCommunicationService(CommunicationStore, clock);
            var deliveryAttempts = new DeliveryAttemptService(
                DeliveryAttempts, new NullDeliveryTargetRepository(), [], [], currentUser, new NullAuditWriter(),
                clock, new NullCatalogRepository(), notifications, outboundCommunications);

            Router = new MatrixInboundRouter(
                DestinationStore, CommunicationStore, deliveryAttempts, SettingsStore,
                new FakeCredentialProtector(), MatrixClient, clock, new NullAuditWriter(),
                conversation: conversation,
                conversationAvailability: conversationOptions is null
                    ? null
                    : new ConversationAvailabilityReader(new InMemoryChatSettingsStore(), conversationOptions),
                interactionOptions: interactionOptions);
        }

        public void ConfigureMatrix()
        {
            var settings = SettingsStore.GetOrCreateAsync(CancellationToken.None).GetAwaiter().GetResult();
            settings.SetSettings("https://matrix.example.test", "@bot:example.test", actorUserId: null, Now);
            settings.SetAccessToken("protected-token", formatVersion: 1, actorUserId: null, Now);
            settings.SetEnabled(true, actorUserId: null, Now);
        }

        public UserMatrixDestination SeedPendingDestination()
        {
            var destination = new UserMatrixDestination(UserId, Now);
            destination.RequestVerification("@friend:example.test", "!room:example.test", "123456", Now);
            DestinationStore.Seed(destination);
            return destination;
        }

        public UserMatrixDestination SeedVerifiedDestination()
        {
            var destination = SeedPendingDestination();
            destination.Verify(Now);
            return destination;
        }

        public DeliveryAttempt SeedSubmittedAttempt()
        {
            var attempt = new DeliveryAttempt(
                requestId: null, UserId, Guid.NewGuid(), "cwa", "42", "epub", convert: false, attemptNumber: 1, Now, "Dune");
            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, Now);
            attempt.TransitionTo(DeliveryAttemptStatus.Submitted, Now);
            DeliveryAttempts.Add(attempt);
            return attempt;
        }

        public void SeedConfirmationAsk(Guid attemptId) => CommunicationStore.All.Add(new OutboundCommunication(
            UserId, OutboundCommunicationTypes.KindleDeliveryConfirmationRequested, "Did it arrive?", null,
            "DeliveryAttempt", attemptId, null, Now));
    }

    private sealed class FakeMatrixSettingsStore : IMatrixSettingsStore
    {
        private MatrixSettings? settings;

        public Task<MatrixSettings?> FindAsync(CancellationToken cancellationToken) => Task.FromResult(settings);

        public Task<MatrixSettings> GetOrCreateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(settings ??= new MatrixSettings(Now));

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class InMemoryUserMatrixDestinationStore : IUserMatrixDestinationStore
    {
        private readonly List<UserMatrixDestination> destinations = [];

        public void Seed(UserMatrixDestination destination) => destinations.Add(destination);

        public Task<UserMatrixDestination?> FindByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(destinations.FirstOrDefault(destination => destination.UserId == userId));

        public Task<UserMatrixDestination?> FindByRoomIdAsync(string roomId, CancellationToken cancellationToken) =>
            Task.FromResult(destinations.FirstOrDefault(destination => destination.RoomId == roomId));

        public Task<UserMatrixDestination> GetOrCreateForUserAsync(
            Guid userId, DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
        {
            var existing = destinations.FirstOrDefault(destination => destination.UserId == userId);
            if (existing is not null) return Task.FromResult(existing);
            var created = new UserMatrixDestination(userId, createdAtUtc);
            destinations.Add(created);
            return Task.FromResult(created);
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeOutboundCommunicationStore : IOutboundCommunicationStore
    {
        public List<OutboundCommunication> All { get; } = [];

        public Task EnqueueAsync(OutboundCommunication communication, CancellationToken cancellationToken)
        {
            All.Add(communication);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OutboundCommunication>> GetUnprocessedBatchAsync(
            int maxCount, IReadOnlyCollection<Guid> heldRecipientUserIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboundCommunication>>(
                All.Where(communication => communication.ProcessedAtUtc is null).Take(maxCount).ToList());

        public Task<OutboundCommunication?> FindMostRecentByTypeAsync(
            Guid recipientUserId, string communicationType, CancellationToken cancellationToken) =>
            Task.FromResult(All
                .Where(communication => communication.RecipientUserId == recipientUserId && communication.CommunicationType == communicationType)
                .MaxBy(communication => communication.CreatedAtUtc));

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class InMemoryDeliveryAttemptRepository : IDeliveryAttemptRepository
    {
        private readonly List<DeliveryAttempt> rows = [];

        public void Add(DeliveryAttempt attempt) => rows.Add(attempt);

        public Task<DeliveryAttempt?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(rows.FirstOrDefault(attempt => attempt.Id == id));

        public Task<IReadOnlyList<DeliveryAttempt>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttempt>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttemptView>> ListRecentAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<DeliveryAttemptView>> ListUnresolvedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttemptView>> ListChainsForAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttempt>> ListRetryableFailedAsync(
            DateTimeOffset olderThanUtc, int maxAttemptNumber, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DeliveryAttempt?> FindLatestAsync(Guid deliveryId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DeliveryTarget?> GetEligibleTargetAsync(DeliveryAttempt attempt, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryAddAsync(DeliveryAttempt attempt, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryTransitionAsync(DeliveryAttempt attempt, DeliveryAttemptStatus status, DateTimeOffset atUtc,
            CancellationToken cancellationToken, string? reason = null, bool retryable = false) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttempt>> ListUnfinishedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ReadyRequestDelivery>> ListUnreleasedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NullDeliveryTargetRepository : IDeliveryTargetRepository
    {
        public Task<IReadOnlyList<DeliveryTarget>> ListForUserWithDeletedAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>([]);

        public Task<DeliveryTarget?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<DeliveryTarget?>(null);

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>([]);

        public Task<IReadOnlyList<DeliveryTarget>> ListAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>([]);

        public void Add(DeliveryTarget target)
        {
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NullCatalogRepository : ICatalogRepository
    {
        public Task<FamilyLibrarian.Domain.Catalog.Work?> FindWorkByExternalReferenceAsync(
            string providerId, string externalId, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Work?>(null);

        public Task<FamilyLibrarian.Domain.Catalog.Work?> FindWorkByIsbn13Async(
            IReadOnlyCollection<string> isbn13s, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Work?>(null);

        public Task<FamilyLibrarian.Domain.Catalog.Work?> GetWorkAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Work?>(null);

        public Task<IReadOnlyList<FamilyLibrarian.Domain.Catalog.ExternalReference>> GetWorkSourcesAsync(
            Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FamilyLibrarian.Domain.Catalog.ExternalReference>>([]);

        public Task<FamilyLibrarian.Domain.Catalog.Author?> FindAuthorByNormalizedNameAsync(
            string normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Author?>(null);

        public Task<FamilyLibrarian.Domain.Catalog.Series?> FindSeriesByNormalizedNameAsync(
            string normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Series?>(null);

        public Task<FamilyLibrarian.Domain.Catalog.Series?> GetSeriesAsync(Guid seriesId, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Series?>(null);

        public Task<FamilyLibrarian.Domain.Catalog.Author?> GetAuthorAsync(Guid authorId, CancellationToken cancellationToken) =>
            Task.FromResult<FamilyLibrarian.Domain.Catalog.Author?>(null);

        public void AddWork(FamilyLibrarian.Domain.Catalog.Work work)
        {
        }

        public void AddAuthor(FamilyLibrarian.Domain.Catalog.Author author)
        {
        }

        public void AddSeries(FamilyLibrarian.Domain.Catalog.Series series)
        {
        }

        public void AddExternalReference(FamilyLibrarian.Domain.Catalog.ExternalReference externalReference)
        {
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NullNotificationRepository : INotificationRepository
    {
        public Task<NotificationEvent?> FindLatestAsync(
            NotificationAudience audience, Guid? recipientUserId, string category, string? subjectType, string? subjectId,
            CancellationToken cancellationToken) => Task.FromResult<NotificationEvent?>(null);

        public Task AddAsync(NotificationEvent notification, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<NotificationReceipt>> ListReceiptsAsync(
            Guid notificationEventId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotificationReceipt>>([]);

        public Task RemoveReceiptsAsync(IReadOnlyList<NotificationReceipt> receipts, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<(NotificationEvent Event, NotificationReceipt? Receipt)>> ListForViewerAsync(
            Guid userId, bool isAdmin, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<(NotificationEvent, NotificationReceipt?)>>([]);

        public Task<NotificationReceipt?> FindReceiptAsync(
            Guid notificationEventId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<NotificationReceipt?>(null);

        public Task AddReceiptAsync(NotificationReceipt receipt, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NullAuditWriter : IAuditWriter
    {
        public Task WriteAsync(string action, string subjectType, string? subjectId, object? detail, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public Guid? UserId => null;
        public string? DisplayName => null;
    }

    private sealed class FakeMatrixClient : IMatrixClient
    {
        public string? LastReply { get; private set; }

        public List<string> Log { get; } = [];

        public bool TypingThrows { get; set; }

        public Task SetTypingAsync(MatrixSettings settings, string accessToken, string roomId, bool typing, CancellationToken cancellationToken)
        {
            Log.Add(typing ? "typing:on" : "typing:off");
            return TypingThrows ? throw new HttpRequestException("homeserver is unwell") : Task.CompletedTask;
        }

        public Task<ConnectionTestOutcome> TestConnectionAsync(
            MatrixSettings settings, string accessToken, CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestOutcome(true, "ok"));

        public Task<MatrixRoomResult> GetOrCreateDirectRoomAsync(
            MatrixSettings settings, string accessToken, string matrixUserId, CancellationToken cancellationToken) =>
            Task.FromResult(MatrixRoomResult.Success("!room:example.test"));

        public Task<SendResult> SendMessageAsync(
            MatrixSettings settings, string accessToken, string roomId, string text, CancellationToken cancellationToken)
        {
            LastReply = text;
            Log.Add("send");
            return Task.FromResult(SendResult.Success());
        }

        public Task<MatrixSyncResult> SyncAsync(
            MatrixSettings settings, string accessToken, string? since, CancellationToken cancellationToken) =>
            Task.FromResult(MatrixSyncResult.Success(since, []));

        public Task<MatrixSendResult> SendRichMessageAsync(
            MatrixSettings settings, string accessToken, string roomId, string plainBody, string htmlBody,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SendResult> EditMessageAsync(
            MatrixSettings settings, string accessToken, string roomId, string eventId, string plainBody,
            string htmlBody, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeCredentialProtector : ICredentialProtector
    {
        public int FormatVersion => 1;
        public string Protect(string providerId, string plaintext) => plaintext;
        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }
}
