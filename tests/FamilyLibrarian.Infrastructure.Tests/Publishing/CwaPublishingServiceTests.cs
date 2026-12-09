using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Catalog;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Domain.Security;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

[TestClass]
public sealed class CwaPublishingServiceTests
{
    [TestMethod]
    public async Task AnImportedApprovedCopyCanBeVerifiedByBytesAfterCanonicalAuthorLookupMisses()
    {
        var context = context_Configured();
        context.CatalogClient.ImportedBookId = "42";
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var formatId = request.Formats.Single().Id;
        context.RequestFulfillment.Requests[formatId] = request;
        var asset = context.CreateAsset(formatId, request.WorkId);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(1, context.Transport.WriteCount, "A title discovery cannot skip handoff as a duplicate.");
        Assert.AreEqual((asset.Format, asset.SizeBytes, asset.Sha256), context.CatalogClient.LastImportedFile);
        Assert.AreEqual(RequestStatus.Available, request.Status);
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual("42", (await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None))!.ExternalBookId);
    }

    [TestMethod]
    public async Task AnAwaitingCopyIsVerifiedByBytesOnBackgroundRecheckWithoutAnotherHandoff()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var import = (await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None))!;
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import.Status);
        context.CatalogClient.ImportedBookId = "43";

        await context.Service.RecheckAwaitingVerificationAsync(CancellationToken.None);

        Assert.AreEqual(LibraryImportStatus.Available, import.Status);
        Assert.AreEqual("43", import.ExternalBookId);
        Assert.AreEqual(1, context.Transport.WriteCount);
    }

    [TestMethod]
    [DataRow("es", "spa", true)]
    [DataRow("es", "fra", false)]
    [DataRow("en", "spa", false)]
    public async Task DestinationVerificationHonorsOnlyTheAcceptedLanguage(string accepted, string actual, bool available)
    {
        var context = context_Configured();
        context.CatalogClient.NextBookId = "42";
        context.CatalogClient.NextLanguage = actual;
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var formatId = request.Formats.Single().Id;
        request.MarkNeedsReview(RequestReviewCategory.PreferenceAmbiguity, "Choose edition", Now,
            [new RequestReviewCandidateInput(formatId, "gutendex", "1234", "The Hobbit", "J. R. R. Tolkien", accepted, null, null, null, false)]);
        request.AcceptReviewCandidate(request.ReviewCandidates.Single().Id, request.UserId, Now);
        context.RequestFulfillment.Requests[formatId] = request;
        await context.Service.PublishAsync(context.CreateAsset(formatId, request.WorkId), CancellationToken.None);
        Assert.AreEqual(accepted, context.CatalogClient.LastAcceptedLanguage);
        Assert.AreEqual(available, request.Status == RequestStatus.Available);
    }

    private const string CollectionTitle = "The Lantern Cycle Books 1-3";

    /// <summary>A request whose requester answered "Take it" to a question about <paramref name="kind"/>.</summary>
    private static Guid AcceptVariant(TestContext context, AcquisitionQuestionKind kind, string offeredTitle, out BookRequest request)
    {
        request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var formatId = request.Formats.Single().Id;
        request.AskQuestion(kind, formatId, "Only a variant was found.",
            [new RequestReviewCandidateInput(formatId, "sample-provider", "ref-1", offeredTitle, "J. R. R. Tolkien", "en", null, null, null, false)], Now);
        request.AcceptReviewCandidate(request.ReviewCandidates.Single().Id, request.UserId, Now);
        context.RequestFulfillment.Requests[formatId] = request;
        return formatId;
    }

    // Live lab (Q-14): an accepted collection landed in CWA as "The Lantern Cycle Books 1-3" but the import stayed
    // AwaitingVerification for ever, because verification looked CWA up by the requested book's title ("The Hobbit" here).
    [TestMethod]
    public async Task AnAcceptedCollectionIsFoundInCwaByItsOwnTitleNotTheRequestedBooksTitle()
    {
        var context = context_Configured();
        context.WorkLookup.Isbn13s = ["9780000000001"];
        context.CatalogClient.CatalogTitle = CollectionTitle;
        context.CatalogClient.NextBookId = "42";
        var formatId = AcceptVariant(context, AcquisitionQuestionKind.CollectionContaining, CollectionTitle, out var request);

        await context.Service.PublishAsync(context.CreateAsset(formatId, request.WorkId), CancellationToken.None);

        Assert.AreEqual(CollectionTitle, context.CatalogClient.LastTitle);
        Assert.AreEqual("J. R. R. Tolkien", context.CatalogClient.LastAuthor, "The author still has to agree.");
        Assert.IsEmpty(context.CatalogClient.LastIsbn13Candidates!, "The requested book's ISBN does not identify the collection.");
        Assert.AreEqual(RequestStatus.Available, request.Status);
    }

    [TestMethod]
    public async Task AnAcceptedCollectionIsAlsoFoundByItsOwnTitleOnARecheck()
    {
        var context = context_Configured();
        context.CatalogClient.CatalogTitle = CollectionTitle;
        context.CatalogClient.NextBookId = null;
        var formatId = AcceptVariant(context, AcquisitionQuestionKind.CollectionContaining, CollectionTitle, out var request);
        var asset = context.CreateAsset(formatId, request.WorkId);
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import!.Status);

        context.CatalogClient.NextBookId = "7";
        await context.Service.RecheckAsync(import.Id, CancellationToken.None);

        Assert.AreEqual(CollectionTitle, context.CatalogClient.LastTitle);
        Assert.AreEqual(LibraryImportStatus.Available, (await context.Repository.FindAsync(import.Id, CancellationToken.None))!.Status);
        Assert.AreEqual(RequestStatus.Available, request.Status);
    }

    [TestMethod]
    public async Task ARequestThatDidNotAcceptACollectionStillLooksUpTheRequestedTitle()
    {
        var context = context_Configured();
        context.CatalogClient.CatalogTitle = CollectionTitle;
        context.CatalogClient.NextBookId = "42";
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Now);
        var formatId = request.Formats.Single().Id;
        context.RequestFulfillment.Requests[formatId] = request;

        await context.Service.PublishAsync(context.CreateAsset(formatId, request.WorkId), CancellationToken.None);

        Assert.AreEqual("The Hobbit", context.CatalogClient.LastTitle);
        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status, "Nothing in CWA carries the requested title.");
    }

    [TestMethod]
    [DataRow(AcquisitionQuestionKind.AbridgedOnly)]
    [DataRow(AcquisitionQuestionKind.PartsOnly)]
    public async Task OnlyAnAcceptedCollectionChangesWhatIsLookedUp(AcquisitionQuestionKind kind)
    {
        var context = context_Configured();
        context.CatalogClient.NextBookId = "42";
        var formatId = AcceptVariant(context, kind, "The Hobbit", out var request);

        await context.Service.PublishAsync(context.CreateAsset(formatId, request.WorkId), CancellationToken.None);

        Assert.AreEqual("The Hobbit", context.CatalogClient.LastTitle);
        Assert.AreEqual(RequestStatus.Available, request.Status);
    }

    private static readonly DateTimeOffset Now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task PublishDoesNothingWhenCwaIsNotConfigured()
    {
        var context = new TestContext();
        var asset = context.CreateAsset();

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.IsNull(await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None));
    }

    [TestMethod]
    public async Task PublishDoesNothingWhenCwaIsDisabled()
    {
        var context = new TestContext();
        context.Settings.SetSettings(
            CwaTransportMode.Local, "/ingest", null, null, null, null, CwaSftpAuthenticationMode.PrivateKey, null, null, null, null, null, Now);
        context.Settings.SetEnabled(false, null, Now);
        context.SettingsStore.Exists = true;
        var asset = context.CreateAsset();

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.IsNull(await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None));
    }

    [TestMethod]
    public async Task ASuccessfulPublishIsMarkedAvailableWhenTheCatalogFindsItImmediately()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = "42";

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(import);
        Assert.AreEqual(LibraryImportStatus.Available, import.Status);
        Assert.AreEqual("42", import.ExternalBookId);
        Assert.AreEqual(1, context.Transport.WriteCount);
    }

    // The lab: two copies of one ebook from two sources were both published, so the library showed it twice.
    [TestMethod]
    public async Task ABookAlreadyInTheLibraryIsNotSentAgainAndTheExistingCopyFulfilsTheFormat()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = "17";
        context.CatalogClient.AlreadyInLibrary = true;

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(0, context.Transport.WriteCount, "A duplicate must not be sent to CWA.");
        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(import);
        Assert.AreEqual(LibraryImportStatus.Available, import.Status);
        Assert.AreEqual("17", import.ExternalBookId, "The existing CWA entry stands in for this copy.");
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState, "The duplicate's local copy is archived.");
        Assert.IsTrue(context.Audit.Entries.Any(entry => entry.Action == FamilyLibrarian.Domain.Audit.AuditActions.AssetPublishSkippedDuplicate));
    }

    [TestMethod]
    public async Task PublishPassesTheWorksKnownIsbnsToTheCatalogClient()
    {
        var context = context_Configured();
        var isbns = new[] { "9780000000001", "9780000000002" };
        context.WorkLookup.Isbn13s = isbns;
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = "42";

        await context.Service.PublishAsync(asset, CancellationToken.None);

        CollectionAssert.AreEquivalent(isbns, context.CatalogClient.LastIsbn13Candidates!.ToArray());
    }

    [TestMethod]
    public async Task APublishNotYetFoundInTheCatalogStaysAwaitingVerification()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = null;

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(import);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import.Status);
        Assert.IsNull(import.ExternalBookId);
    }

    [TestMethod]
    public async Task APermissionRefusalAndAConnectionFailureAreExplainedDifferently()
    {
        var refused = context_Configured();
        var refusedAsset = refused.CreateAsset();
        refused.Transport.WriteException = new UnauthorizedAccessException("Access to the path '/ingest/x.epub' is denied.");
        await refused.Service.PublishAsync(refusedAsset, CancellationToken.None);

        var dropped = context_Configured();
        var droppedAsset = dropped.CreateAsset();
        dropped.Transport.WriteException = new IOException("Broken pipe");
        await dropped.Service.PublishAsync(droppedAsset, CancellationToken.None);

        var refusedReason = (await refused.Repository.FindByAssetIdAsync(refusedAsset.Id, CancellationToken.None))!.FailureReason!;
        var droppedReason = (await dropped.Repository.FindByAssetIdAsync(droppedAsset.Id, CancellationToken.None))!.FailureReason!;
        StringAssert.Contains(refusedReason, "does not have permission to add files");
        StringAssert.Contains(refusedReason, "Technical detail:");
        Assert.IsFalse(droppedReason.Contains("does not have permission", StringComparison.OrdinalIgnoreCase), droppedReason);
        StringAssert.Contains(droppedReason, "Broken pipe");
        StringAssert.Contains(
            refused.Audit.Entries.Single(entry => entry.Action == "asset.publish_failed").Detail!.ToString()!,
            "does not have permission");
    }

    [TestMethod]
    public async Task ATransportFailureIsRecordedAsFailedRatherThanThrowing()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.Transport.ThrowOnWrite = true;

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(import);
        Assert.AreEqual(LibraryImportStatus.Failed, import.Status);
        Assert.IsNotNull(import.FailureReason);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry => entry.Action == "asset.publish_failed"));
    }

    [TestMethod]
    public async Task RecheckRetriesTheWholeHandoffWhenPreviouslyFailed()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.Transport.ThrowOnWrite = true;
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.Failed, import!.Status);

        context.Transport.ThrowOnWrite = false;
        context.CatalogClient.NextBookId = "99";
        var handled = await context.Service.RecheckAsync(import.Id, CancellationToken.None);

        Assert.IsTrue(handled);
        var reloaded = await context.Repository.FindAsync(import.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.Available, reloaded!.Status);
        Assert.AreEqual("99", reloaded.ExternalBookId);
    }

    [TestMethod]
    public async Task RecheckJustReVerifiesWhenAwaitingVerification()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = null;
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import!.Status);
        Assert.AreEqual(1, context.Transport.WriteCount);

        context.CatalogClient.NextBookId = "7";
        await context.Service.RecheckAsync(import.Id, CancellationToken.None);

        var reloaded = await context.Repository.FindAsync(import.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.Available, reloaded!.Status);
        // Re-verification never re-transports the file.
        Assert.AreEqual(1, context.Transport.WriteCount);
        // Found on this pass -- no need to re-signal the watcher.
        Assert.AreEqual(0, context.Transport.TouchCount);
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual(1, context.StagingStore.Deleted.Count);
    }

    [TestMethod]
    public async Task RecheckTouchesTheTransportWhenStillNotFound()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = null;
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import!.Status);

        // Still not found on this recheck -- CWA may have missed the file
        // entirely (stopped/restarting at handoff time), so give its watcher
        // another chance without re-uploading.
        await context.Service.RecheckAsync(import.Id, CancellationToken.None);

        var reloaded = await context.Repository.FindAsync(import.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, reloaded!.Status);
        Assert.AreEqual(1, context.Transport.WriteCount);
        Assert.AreEqual(1, context.Transport.TouchCount);
    }

    [TestMethod]
    public async Task ConfirmedCwaImportCompletesTheMatchingSingleFormatRequest()
    {
        var context = context_Configured();
        context.CatalogClient.NextBookId = "42";
        var workId = Guid.NewGuid();
        var request = new BookRequest(
            Guid.NewGuid(),
            workId,
            [RequestMediaType.Ebook],
            requesterNote: null,
            Now);
        var formatId = request.Formats.Single().Id;
        context.RequestFulfillment.Requests[formatId] = request;
        var asset = context.CreateAsset(formatId, workId);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(RequestStatus.Available, request.Status);
        Assert.AreEqual(RequestFormatStatus.Available, request.Formats.Single().Status);
        Assert.AreEqual(RequestStatus.Available, request.StatusHistory.Last().ToStatus);

        var notification = context.NotificationRepository.Added.Single();
        Assert.AreEqual(NotificationAudience.SingleUser, notification.Audience);
        Assert.AreEqual(request.UserId, notification.RecipientUserId);
        Assert.AreEqual("\"The Hobbit\" is available", notification.Title);
    }

    [TestMethod]
    public async Task ConfirmedCwaImportReleasesADeliveryAttemptForAParticipantWhoAskedForKindle()
    {
        var context = context_Configured();
        context.CatalogClient.NextBookId = "42";
        var target = new DeliveryTarget(
            Guid.NewGuid(), DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", Now);
        context.DeliveryTargets.Add(target);
        var workId = Guid.NewGuid();
        var request = new BookRequest(
            target.UserId, workId, [RequestMediaType.Ebook], requesterNote: null, Now, deliveryTargetIds: [target.Id]);
        var formatId = request.Formats.Single().Id;
        context.RequestFulfillment.Requests[formatId] = request;
        var asset = context.CreateAsset(formatId, workId);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var attempt = context.DeliveryAttempts.Rows.Single();
        Assert.AreEqual(request.Id, attempt.RequestId);
        Assert.AreEqual(target.UserId, attempt.UserId);
        Assert.AreEqual(target.Id, attempt.DeliveryTargetId);
        Assert.AreEqual("42", attempt.ExternalBookId);
    }

    [TestMethod]
    public async Task AnAudiobookOnlyAvailabilityNeverReleasesADeliveryAttempt()
    {
        var context = context_Configured();
        context.CatalogClient.NextBookId = "42";
        var target = new DeliveryTarget(
            Guid.NewGuid(), DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", Now);
        context.DeliveryTargets.Add(target);
        var workId = Guid.NewGuid();
        // Kindle delivery requires the ebook format, so this request only asks
        // for it -- the asset below is created as an audiobook regardless
        // (the format published, not the delivery target, decides eligibility).
        var request = new BookRequest(
            target.UserId, workId, [RequestMediaType.Ebook], requesterNote: null, Now, deliveryTargetIds: [target.Id]);
        request.Join(Guid.NewGuid(), [RequestMediaType.Audiobook], null, Now);
        var audiobookFormatId = request.Formats.Single(format => format.MediaType == RequestMediaType.Audiobook).Id;
        context.RequestFulfillment.Requests[audiobookFormatId] = request;
        var asset = context.CreateAsset(audiobookFormatId, workId);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(0, context.DeliveryAttempts.Rows.Count);
    }

    [TestMethod]
    public async Task AutomaticRecheckVerifiesEveryAwaitingImportWithoutSendingItAgain()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = null;
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import!.Status);

        context.CatalogClient.NextBookId = "8";
        var checkedCount = await context.Service.RecheckAwaitingVerificationAsync(CancellationToken.None);

        var reloaded = await context.Repository.FindAsync(import.Id, CancellationToken.None);
        Assert.AreEqual(1, checkedCount);
        Assert.AreEqual(LibraryImportStatus.Available, reloaded!.Status);
        Assert.AreEqual(1, context.Transport.WriteCount);
    }

    [TestMethod]
    public async Task AVerifiedImportArchivesTheAssetAndDeletesTheTrustedBytes()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = "42";

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        var deleted = context.StagingStore.Deleted.Single();
        Assert.AreEqual(MediaAssetStorageState.Trusted, deleted.Zone);
        Assert.AreEqual(asset.StoredFilename, deleted.StoredFilename);
    }

    [TestMethod]
    public async Task ACleanupFailureAfterVerificationStillLeavesTheImportAvailable()
    {
        // The request/import outcome the household sees must never depend on
        // an unrelated local filesystem cleanup succeeding.
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextBookId = "42";
        context.StagingStore.ThrowOnDelete = true;

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.Available, import!.Status);
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry => entry.Action == "asset.archive_cleanup_failed"));
    }

    [TestMethod]
    public async Task AnAmbiguousMatchStaysAwaitingVerificationAndWritesAnAuditEntry()
    {
        var context = context_Configured();
        var asset = context.CreateAsset();
        context.CatalogClient.NextAmbiguousCandidates =
        [
            new CandidateBook("1", "The Hobbit", "J. R. R. Tolkien"),
            new CandidateBook("2", "The Hobbit (Illustrated)", "J. R. R. Tolkien")
        ];

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var import = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(LibraryImportStatus.AwaitingVerification, import!.Status);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry => entry.Action == "asset.match_ambiguous"));
    }

    [TestMethod]
    public async Task RecheckOnAnUnknownImportReturnsFalse()
    {
        var context = context_Configured();

        var handled = await context.Service.RecheckAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.IsFalse(handled);
    }

    private static TestContext context_Configured()
    {
        var context = new TestContext();
        context.Settings.SetSettings(
            CwaTransportMode.Local, "/ingest", null, null, null, null, CwaSftpAuthenticationMode.PrivateKey, null, null, null, null, null, Now);
        context.Settings.SetEnabled(true, null, Now);
        context.SettingsStore.Exists = true;
        return context;
    }

    private sealed class TestContext
    {
        public TestContext()
        {
            SettingsStore = new FakeCwaSettingsStore(Settings);
            Repository = new FakeLibraryImportRepository();
            Assets = new FakeAssetLookup();
            StagingStore = new FakeStagingStore();
            TransportFactory = new FakeTransportFactory(Transport);
            CatalogClient = new FakeCatalogClient { Transport = Transport };
            RequestFulfillment = new FakeRequestFulfillmentStore();
            WorkLookup = new FakeWorkLookup();
            Audit = new RecordingAuditWriter();
            NotificationRepository = new RecordingNotificationRepository();
            DeliveryAttempts = new InMemoryDeliveryAttemptRepository();
            DeliveryTargets = new InMemoryDeliveryTargetRepository();
            DeliveryAttempts.Targets = DeliveryTargets.Rows;

            Service = new CwaPublishingService(
                SettingsStore, Repository, Assets, StagingStore, TransportFactory, CatalogClient, RequestFulfillment, WorkLookup,
                Audit, new FixedClock(),
                new NotificationService(NotificationRepository, new StubCurrentUser(), new FixedClock()),
                new DeliveryAttemptService(
                    DeliveryAttempts, DeliveryTargets, [], [], new StubCurrentUser(), Audit, new FixedClock(),
                    new NullCatalogRepository(),
                    new NotificationService(NotificationRepository, new StubCurrentUser(), new FixedClock()),
                    new OutboundCommunicationService(new NullOutboundCommunicationStore(), new FixedClock())));
        }

        public CwaSettings Settings { get; } = new(Now);

        public FakeCwaSettingsStore SettingsStore { get; }

        public FakeLibraryImportRepository Repository { get; }

        public FakeAssetLookup Assets { get; }

        public FakeStagingStore StagingStore { get; }

        public FakeTransport Transport { get; } = new();

        public FakeTransportFactory TransportFactory { get; }

        public FakeCatalogClient CatalogClient { get; }

        public FakeRequestFulfillmentStore RequestFulfillment { get; }

        public FakeWorkLookup WorkLookup { get; }

        public RecordingAuditWriter Audit { get; }

        public RecordingNotificationRepository NotificationRepository { get; }

        public InMemoryDeliveryAttemptRepository DeliveryAttempts { get; }

        public InMemoryDeliveryTargetRepository DeliveryTargets { get; }

        public CwaPublishingService Service { get; }

        public MediaAsset CreateAsset(Guid? associatedRequestFormatId = null, Guid? workId = null)
        {
            var asset = new MediaAsset(
                workId ?? Guid.NewGuid(),
                editionId: null,
                RequestMediaType.Ebook,
                ".epub",
                "My Book.epub",
                $"{Guid.NewGuid():N}.epub",
                sizeBytes: 1024,
                sha256: new string('a', 64),
                detectedMimeType: "application/epub+zip",
                associatedRequestFormatId: associatedRequestFormatId ?? Guid.NewGuid(),
                sourceAcquisitionCandidateId: null,
                Now);
            // Only a Trusted asset ever reaches the publishing service in
            // production (ApprovalService transitions it before dispatching).
            asset.TransitionStorageState(MediaAssetStorageState.Processing, Now);
            asset.TransitionStorageState(MediaAssetStorageState.Trusted, Now);
            Assets.Assets[asset.Id] = asset;
            return asset;
        }
    }

    private sealed class FakeCwaSettingsStore(CwaSettings settings) : ICwaSettingsStore
    {
        /// <summary>Mirrors "a row has been saved" — false until a test explicitly configures it, matching production's null-until-first-configure behavior.</summary>
        public bool Exists { get; set; }

        public Task<CwaSettings?> FindAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Exists ? settings : null);

        public Task<CwaSettings> GetOrCreateAsync(CancellationToken cancellationToken) => Task.FromResult(settings);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeLibraryImportRepository : ILibraryImportRepository
    {
        private readonly Dictionary<Guid, LibraryImport> _byId = [];

        public Task<LibraryImport?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(_byId.GetValueOrDefault(id));

        public Task<LibraryImport?> FindByAssetIdAsync(Guid assetId, CancellationToken cancellationToken) =>
            Task.FromResult(_byId.Values.FirstOrDefault(import => import.AssetId == assetId));

        public Task<IReadOnlyList<LibraryImportView>> ListRecentAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<LibraryImportView>> ListUnresolvedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<LibraryImportView>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListAwaitingVerificationIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(
                _byId.Values
                    .Where(import => import.Status == LibraryImportStatus.AwaitingVerification)
                    .Select(import => import.Id)
                    .ToArray());

        public void Add(LibraryImport import) => _byId[import.Id] = import;

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeAssetLookup : ISecurityEvaluationRepository
    {
        public Dictionary<Guid, MediaAsset> Assets { get; } = [];

        public Task<MediaAsset?> FindAssetAsync(Guid assetId, CancellationToken cancellationToken) =>
            Task.FromResult(Assets.GetValueOrDefault(assetId));

        public Task<IReadOnlyList<MediaAsset>> FindAssetsByBundleIdAsync(Guid bundleId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SecurityEvaluation?> FindLatestEvaluationAsync(Guid assetId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void AddEvaluation(SecurityEvaluation evaluation) => throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeStagingStore : IAssetStagingStore
    {
        public List<(MediaAssetStorageState Zone, string StoredFilename)> Deleted { get; } = [];

        public bool ThrowOnDelete { get; set; }

        public Task<StagedFile> WriteToQuarantineAsync(
            Stream content, string originalFilename, long maxSizeBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Stream> OpenAsync(
            MediaAssetStorageState zone, string storedFilename, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream([1, 2, 3]));

        public Task MoveAsync(
            MediaAssetStorageState fromZone,
            MediaAssetStorageState toZone,
            string storedFilename,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(
            MediaAssetStorageState zone, string storedFilename, CancellationToken cancellationToken)
        {
            if (ThrowOnDelete)
            {
                throw new IOException("Simulated delete failure.");
            }

            Deleted.Add((zone, storedFilename));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTransport : ICwaIngestTransport
    {
        public int WriteCount { get; private set; }

        public int TouchCount { get; private set; }

        public bool ThrowOnWrite { get; set; }

        public Exception? WriteException { get; set; }

        public Task WriteAsync(Stream content, string targetFilename, CancellationToken cancellationToken)
        {
            if (WriteException is not null)
            {
                throw WriteException;
            }

            if (ThrowOnWrite)
            {
                throw new IOException("Simulated transport failure.");
            }

            WriteCount++;
            return Task.CompletedTask;
        }

        public Task TouchAsync(string targetFilename, CancellationToken cancellationToken)
        {
            TouchCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTransportFactory(FakeTransport transport) : ICwaIngestTransportFactory
    {
        public ICwaIngestTransport Create(CwaSettings settings) => transport;
    }

    private sealed class FakeCatalogClient : ICwaCatalogClient
    {
        public string? ImportedBookId { get; set; }

        public (string Format, long SizeBytes, string Sha256)? LastImportedFile { get; private set; }

        public Task<BookMatchResult> FindImportedFileAsync(
            string title, string format, long sizeBytes, string sha256, CancellationToken cancellationToken,
            string? acceptedLanguage = null)
        {
            Assert.IsTrue(Transport!.WriteCount > 0, "Exact-file confirmation is only used after handoff.");
            LastImportedFile = (format, sizeBytes, sha256);
            return Task.FromResult(ImportedBookId is null ? BookMatchResult.NoMatchResult :
                BookMatchResult.Match(new CandidateBook(ImportedBookId, title, "Different byline", acceptedLanguage)));
        }

        /// <summary>
        /// Like a real CWA, the catalog only lists a book once a file has been imported, unless the test says the
        /// book was already in the library. Before the duplicate check the catalog was only asked after a write.
        /// </summary>
        public FakeTransport? Transport { get; init; }

        public bool AlreadyInLibrary { get; set; }

        public string? NextBookId { get; set; }

        public string? NextLanguage { get; set; }

        public IReadOnlyList<CandidateBook>? NextAmbiguousCandidates { get; set; }

        public IReadOnlyCollection<string>? LastIsbn13Candidates { get; private set; }

        public string? LastAcceptedLanguage { get; private set; }

        public string? LastTitle { get; private set; }

        public string? LastAuthor { get; private set; }

        /// <summary>
        /// When set, CWA holds the book under exactly this title (a collection is filed under its own title, not the
        /// requested book's), so a lookup by any other title finds nothing.
        /// </summary>
        public string? CatalogTitle { get; set; }

        public Task<BookMatchResult> FindBookIdAsync(
            string title, string? author, IReadOnlyCollection<string> isbn13Candidates, CancellationToken cancellationToken,
            string? acceptedLanguage = null)
        {
            LastTitle = title;
            LastAuthor = author;
            LastIsbn13Candidates = isbn13Candidates;
            LastAcceptedLanguage = acceptedLanguage;
            if (CatalogTitle is not null && !string.Equals(title, CatalogTitle, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(BookMatchResult.NoMatchResult);
            }

            if (Transport is { WriteCount: 0 } && !AlreadyInLibrary)
            {
                return Task.FromResult(BookMatchResult.NoMatchResult);
            }

            if (NextAmbiguousCandidates is not null)
            {
                return Task.FromResult(BookMatchResult.Ambiguous(NextAmbiguousCandidates));
            }

            return Task.FromResult(NextBookId is null
                ? BookMatchResult.NoMatchResult
                : new DeterministicBookMatcher().ResolveUnique([new CandidateBook(NextBookId, CatalogTitle ?? title, author, NextLanguage)], acceptedLanguage));
        }
    }

    private sealed class FakeRequestFulfillmentStore : IBookRequestFulfillmentStore
    {
        public Dictionary<Guid, BookRequest> Requests { get; } = [];

        public Task<BookRequest?> FindByFormatIdAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
            Task.FromResult(Requests.GetValueOrDefault(requestFormatId));
    }

    private sealed class FakeWorkLookup : IWorkLookup
    {
        public IReadOnlyList<string> Isbn13s { get; set; } = [];

        public Task<WorkSummary?> FindAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<WorkSummary?>(new WorkSummary(workId, "The Hobbit", "J. R. R. Tolkien", Isbn13s));
    }

    private sealed class InMemoryDeliveryAttemptRepository : IDeliveryAttemptRepository
    {
        public List<DeliveryAttempt> Rows { get; } = [];

        public Task<DeliveryAttempt?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.SingleOrDefault(row => row.Id == id));

        public Task<IReadOnlyList<DeliveryAttempt>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryAttempt>>(Rows.Where(row => row.RequestId == requestId).ToArray());

        public Task<IReadOnlyList<DeliveryAttempt>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryAttempt>>(Rows.Where(row => row.UserId == userId).ToArray());

        public Task<IReadOnlyList<DeliveryAttemptView>> ListRecentAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException("Not exercised by these tests.");
        public Task<IReadOnlyList<DeliveryAttemptView>> ListUnresolvedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttemptView>> ListChainsForAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DeliveryAttempt>> ListRetryableFailedAsync(
            DateTimeOffset olderThanUtc, int maxAttemptNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryAttempt>>([]);

        public IReadOnlyList<DeliveryTarget> Targets { get; set; } = [];
        public Task<DeliveryTarget?> GetEligibleTargetAsync(DeliveryAttempt attempt, CancellationToken cancellationToken) =>
            Task.FromResult(Targets.SingleOrDefault(target => target.Id == attempt.DeliveryTargetId &&
                target.UserId == attempt.UserId && target.IsEnabled));
        public Task<DeliveryAttempt?> FindLatestAsync(Guid deliveryId, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.Where(row => row.DeliveryId == deliveryId).OrderByDescending(row => row.AttemptNumber).FirstOrDefault());
        public Task<bool> TryAddAsync(DeliveryAttempt attempt, CancellationToken cancellationToken)
        {
            if (Rows.Any(row => row.DeliveryId == attempt.DeliveryId && row.AttemptNumber == attempt.AttemptNumber ||
                attempt.RequestId != null && row.RequestId == attempt.RequestId && row.UserId == attempt.UserId &&
                row.AttemptNumber == 1 && attempt.AttemptNumber == 1)) return Task.FromResult(false);
            Rows.Add(attempt);
            return Task.FromResult(true);
        }
        public Task<bool> TryTransitionAsync(DeliveryAttempt attempt, DeliveryAttemptStatus status, DateTimeOffset atUtc,
            CancellationToken cancellationToken, string? reason = null, bool retryable = false)
        {
            attempt.TransitionTo(status, atUtc, reason, retryable);
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<DeliveryAttempt>> ListUnfinishedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryAttempt>>(Rows.Where(row => row.Status is DeliveryAttemptStatus.Pending or DeliveryAttemptStatus.Submitting).ToArray());
        public Task<IReadOnlyList<ReadyRequestDelivery>> ListUnreleasedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadyRequestDelivery>>([]);
        public void Add(DeliveryAttempt attempt) => Rows.Add(attempt);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class InMemoryDeliveryTargetRepository : IDeliveryTargetRepository
    {
        public List<DeliveryTarget> Rows { get; } = [];

        public Task<DeliveryTarget?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.SingleOrDefault(row => row.Id == id));

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(Rows.Where(row => row.UserId == userId && !row.IsDeleted).ToArray());

        public Task<IReadOnlyList<DeliveryTarget>> ListForUserWithDeletedAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(Rows.Where(row => row.UserId == userId).ToArray());

        public Task<IReadOnlyList<DeliveryTarget>> ListAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeliveryTarget>>(Rows.ToArray());

        public void Add(DeliveryTarget target) => Rows.Add(target);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public List<(string Action, string SubjectType, string? SubjectId, object? Detail)> Entries { get; } = [];

        public Task WriteAsync(
            string action, string subjectType, string? subjectId, object? detail, CancellationToken cancellationToken)
        {
            Entries.Add((action, subjectType, subjectId, detail));
            return Task.CompletedTask;
        }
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

    /// <summary>Records what would have been written, without a real store behind it.</summary>
    private sealed class NullCatalogRepository : ICatalogRepository
    {
        public Task<Work?> FindWorkByExternalReferenceAsync(
            string providerId, string externalId, CancellationToken cancellationToken) =>
            Task.FromResult<Work?>(null);

        public Task<Work?> FindWorkByIsbn13Async(
            IReadOnlyCollection<string> isbn13s, CancellationToken cancellationToken) =>
            Task.FromResult<Work?>(null);

        public Task<Work?> GetWorkAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<Work?>(null);

        public Task<IReadOnlyList<ExternalReference>> GetWorkSourcesAsync(
            Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalReference>>([]);

        public Task<Author?> FindAuthorByNormalizedNameAsync(
            string normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult<Author?>(null);

        public Task<Series?> FindSeriesByNormalizedNameAsync(
            string normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult<Series?>(null);

        public Task<Series?> GetSeriesAsync(Guid seriesId, CancellationToken cancellationToken) =>
            Task.FromResult<Series?>(null);

        public Task<Author?> GetAuthorAsync(Guid authorId, CancellationToken cancellationToken) =>
            Task.FromResult<Author?>(null);

        public void AddWork(Work work)
        {
        }

        public void AddAuthor(Author author)
        {
        }

        public void AddSeries(Series series)
        {
        }

        public void AddExternalReference(ExternalReference externalReference)
        {
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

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

    private sealed class RecordingNotificationRepository : INotificationRepository
    {
        public List<NotificationEvent> Added { get; } = [];

        public Task<NotificationEvent?> FindLatestAsync(
            NotificationAudience audience,
            Guid? recipientUserId,
            string category,
            string? subjectType,
            string? subjectId,
            CancellationToken cancellationToken) =>
            Task.FromResult<NotificationEvent?>(null);

        public Task AddAsync(NotificationEvent notification, CancellationToken cancellationToken)
        {
            Added.Add(notification);
            return Task.CompletedTask;
        }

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
}
