using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Domain.Security;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

[TestClass]
public sealed class AudiobookshelfPublishingServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task PublishDoesNothingWhenAudiobookshelfIsNotConfigured()
    {
        var context = new TestContext();
        var asset = context.CreateAsset();

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.IsNull(await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None));
    }

    [TestMethod]
    public async Task ASuccessfulUploadWithAReturnedIdIsMarkedDeliveredImmediately()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_new", null);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(delivery);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual("li_new", delivery.ExternalItemId);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task AnExistingMatchingItemShortCircuitsTheUpload()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = "li_already-there";

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(delivery);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual("li_already-there", delivery.ExternalItemId);
        Assert.AreEqual(0, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task AFailedUploadIsRecordedAsFailedRatherThanThrowing()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "Upload rejected.");

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.IsNotNull(delivery);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Failed, delivery.Status);
        Assert.AreEqual("Upload rejected.", delivery.FailureReason);
    }

    [TestMethod]
    public async Task RecheckRetriesTheWholeUploadWhenPreviouslyFailed()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "boom");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Failed, delivery!.Status);

        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_retry", null);
        var handled = await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        Assert.IsTrue(handled);
        var reloaded = await context.Repository.FindAsync(delivery.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, reloaded!.Status);
        Assert.AreEqual("li_retry", reloaded.ExternalItemId);
    }

    [TestMethod]
    public async Task ASuccessfulUploadArchivesTheAssetAndDeletesTheTrustedBytes()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_new", null);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        var deleted = context.StagingStore.Deleted.Single();
        Assert.AreEqual(MediaAssetStorageState.Trusted, deleted.Zone);
        Assert.AreEqual(asset.StoredFilename, deleted.StoredFilename);
    }

    [TestMethod]
    public async Task AnExistingMatchArchivesTheAssetAndDeletesTheTrustedBytes()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = "li_already-there";

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual(1, context.StagingStore.Deleted.Count);
    }

    [TestMethod]
    public async Task ACleanupFailureAfterDeliveryStillLeavesTheDeliveryDelivered()
    {
        // The request/delivery outcome the household sees must never depend
        // on an unrelated local filesystem cleanup succeeding.
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = "li_already-there";
        context.StagingStore.ThrowOnDelete = true;

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery!.Status);
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry => entry.Action == "asset.archive_cleanup_failed"));
    }

    [TestMethod]
    public async Task ADeferredMatchFoundOnRecheckArchivesTheAssetAndDeletesTheTrustedBytes()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, null, null);
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Verifying, delivery!.Status);
        Assert.AreEqual(MediaAssetStorageState.Trusted, asset.StorageState);

        context.ApiClient.ExistingItemId = "li_found-on-recheck";
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        var reloaded = await context.Repository.FindAsync(delivery.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, reloaded!.Status);
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual(1, context.StagingStore.Deleted.Count);
    }

    [TestMethod]
    public async Task AutomaticRecheckVerifiesEveryAwaitingDeliveryWithoutSendingItAgain()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, null, null);
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Verifying, delivery!.Status);

        context.ApiClient.ExistingItemId = "li_found-on-automatic-recheck";
        var checkedCount = await context.Service.RecheckAwaitingVerificationAsync(CancellationToken.None);

        var reloaded = await context.Repository.FindAsync(delivery.Id, CancellationToken.None);
        Assert.AreEqual(1, checkedCount);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, reloaded!.Status);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task ASuccessfulBundleUploadArchivesEveryTrackAndDeletesEachTrustedFile()
    {
        var context = ConfiguredContext();
        var tracks = context.CreateBundleTracks(3);
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_bundle", null);

        await context.Service.PublishBundleAsync(tracks, CancellationToken.None);

        Assert.IsTrue(tracks.All(track => track.StorageState == MediaAssetStorageState.Archived));
        Assert.AreEqual(3, context.StagingStore.Deleted.Count);
        Assert.AreEqual(1, context.ApiClient.BundleUploadCount);
    }

    [TestMethod]
    public async Task TwoTracksApprovedTogetherPublishTheBundleOnlyOnce()
    {
        // The last two tracks of a set can be approved at the same moment; each then sees every sibling Trusted and
        // asks for the bundle to be published. Audiobookshelf only shows an uploaded item after a scan, so the
        // "already there?" lookup cannot catch the second request. Only one of them may upload.
        var context = ConfiguredContext();
        var tracks = context.CreateBundleTracks(3);
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, null, null);
        context.ApiClient.BundleUploadDelay = TimeSpan.FromMilliseconds(150);

        await Task.WhenAll(
            context.Service.PublishBundleAsync(tracks, CancellationToken.None),
            context.Service.PublishBundleAsync(tracks, CancellationToken.None));

        Assert.AreEqual(1, context.ApiClient.BundleUploadCount);
    }

    [TestMethod]
    public async Task AFailedBundleDeliveryIsUploadedAgainWhenPublishedAgain()
    {
        var context = ConfiguredContext();
        var tracks = context.CreateBundleTracks(3);
        context.ApiClient.ExistingItemId = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "boom");
        await context.Service.PublishBundleAsync(tracks, CancellationToken.None);

        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_bundle", null);
        await context.Service.PublishBundleAsync(tracks, CancellationToken.None);

        Assert.AreEqual(2, context.ApiClient.BundleUploadCount);
    }

    [TestMethod]
    public async Task AnAmbiguousExistingMatchDoesNotShortCircuitAndUploadsInstead()
    {
        // Guards against the naive-matcher bug: guessing one of several
        // matching library items as "already delivered" risks attaching the
        // wrong edition, so ambiguity must fall through to a normal upload.
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.AmbiguousCandidates =
        [
            new CandidateBook("1", "The Hobbit", "J. R. R. Tolkien"),
            new CandidateBook("2", "The Hobbit (Illustrated)", "J. R. R. Tolkien")
        ];
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_new", null);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = await context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery!.Status);
        Assert.AreEqual("li_new", delivery.ExternalItemId);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry => entry.Action == "asset.match_ambiguous"));
    }

    [TestMethod]
    public async Task RecheckOnAnUnknownDeliveryReturnsFalse()
    {
        var context = ConfiguredContext();

        var handled = await context.Service.RecheckAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.IsFalse(handled);
    }

    // ---- 77-10: readiness, classified failures and lost-response recovery -------------------------------------------------

    private static AudiobookshelfDelivery Delivery(TestContext context, MediaAsset asset) =>
        context.Repository.FindByAssetIdAsync(asset.Id, CancellationToken.None).GetAwaiter().GetResult()!;

    private static BookMatchResult OurItem(string id = "li_ours") =>
        BookMatchResult.Match(new CandidateBook(id, "The Hobbit", "J. R. R. Tolkien"));

    [TestMethod]
    public async Task APermissionRefusalIsFailedWithTheRecoveryActionAndRetryingAfterTheFixDelivers()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(
            false, null, "Upload failed with status 403.", 403, "A user with upload permissions is required");

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Failed, delivery.Status, "A refusal sent nothing, so publishing again is safe.");
        StringAssert.Contains(delivery.FailureReason, "Can Upload");
        StringAssert.Contains(delivery.FailureReason, "Retry publishing");
        StringAssert.Contains(delivery.FailureReason, "HTTP 403 - A user with upload permissions is required");
        Assert.AreEqual(MediaAssetStorageState.Trusted, asset.StorageState, "The validated file is kept for the retry.");

        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_fixed", null);
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual(2, context.ApiClient.UploadCount);
        Assert.AreEqual(1, context.StagingStore.Opened.Distinct().Count(), "Both attempts used the one validated file; nothing was fetched again.");
        Assert.AreEqual(asset.StoredFilename, context.StagingStore.Opened[0]);
    }

    [TestMethod]
    public async Task APermissionRefusalIsNotMistakenForAnUncertainOutcome()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "Upload failed with status 403.", 403, "Forbidden");

        await context.Service.PublishAsync(asset, CancellationToken.None);
        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(2, context.ApiClient.UploadCount, "A definite refusal may be uploaded again.");
        Assert.AreEqual(2, context.Audit.Entries.Count(entry => entry.Action == "asset.publish_failed"));
    }

    [TestMethod]
    public async Task AServerErrorHoldsTheDeliveryForReviewInsteadOfFailingItAndNothingIsUploadedAgain()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(
            false, null, "Upload failed with status 500.", 500, "no files provided, or upload directory already exists");

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "not known whether the upload arrived");
        Assert.AreEqual(MediaAssetStorageState.Trusted, asset.StorageState);
        Assert.AreEqual(0, context.StagingStore.Deleted.Count, "The trusted copy stays until the item is seen in the library.");

        // Approving the same file again must not send it a second time.
        await context.Service.PublishAsync(asset, CancellationToken.None);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task ATimeoutIsRecordedAsUncertainRatherThanEscapingAsACancellation()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new TaskCanceledException("The request was canceled.", new TimeoutException("Timed out."));

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "time limit");
    }

    [TestMethod]
    public async Task AGenuineCancellationStillUnwindsInsteadOfBeingRecordedAsAFailure()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        using var source = new CancellationTokenSource();
        context.ApiClient.UploadDelay = TimeSpan.FromSeconds(30);
        var publishing = context.Service.PublishAsync(asset, source.Token);
        await source.CancelAsync();

        await Assert.ThrowsAsync<TaskCanceledException>(() => publishing);
    }

    [TestMethod]
    public async Task ABrokenPipeIsAnInterruptedUploadAndNeverReadAsAMissingPermission()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new HttpRequestException(
            "Error while copying content to a stream.", new IOException("Broken pipe", new System.Net.Sockets.SocketException(32)));

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "interrupted");
        StringAssert.Contains(delivery.FailureReason, "does not show a missing permission");
        Assert.IsFalse(delivery.FailureReason!.Contains("enable Can Upload", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(delivery.FailureReason, "Broken pipe", "The technical detail is preserved.");
    }

    [TestMethod]
    public async Task AConnectionThatWasNeverMadeIsAFailureThatCertainlySentNothing()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new HttpRequestException(
            HttpRequestError.ConnectionError, "Connection refused", new System.Net.Sockets.SocketException(111));

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Failed, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "could not connect");
    }

    [TestMethod]
    public async Task AFailureMessageNeverCarriesTheTokenOrCredentialsFromTheServerText()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(
            false, null, "Upload failed with status 400.", 400,
            "bad request for Authorization: Bearer abcdef0123456789abcdef via https://user:hunter2@abs.example/api/upload");

        await context.Service.PublishAsync(asset, CancellationToken.None);

        var reason = Delivery(context, asset).FailureReason!;
        Assert.IsFalse(reason.Contains("abcdef0123456789", StringComparison.Ordinal));
        Assert.IsFalse(reason.Contains("hunter2", StringComparison.Ordinal));
        StringAssert.Contains(reason, "[redacted]");
    }

    [TestMethod]
    public async Task ALostResponseIsReconciledByTheExactUploadFolderAndNeverUploadedTwice()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new HttpRequestException("The response ended prematurely.", new IOException("reset"));
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);

        // Audiobookshelf has not scanned the upload yet: nothing is found, and nothing is uploaded again.
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        Assert.AreEqual(1, context.ApiClient.UploadCount);

        // The scan finished: the item in our upload folder is ours.
        context.ApiClient.UploadedItem = OurItem();
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual("li_ours", delivery.ExternalItemId);
        Assert.AreEqual(1, context.ApiClient.UploadCount, "The lost response never became a second upload.");
        Assert.AreEqual(MediaAssetStorageState.Archived, asset.StorageState);
        Assert.AreEqual(1, context.StagingStore.Deleted.Count);
    }

    [TestMethod]
    public async Task TheAutomaticRecheckResolvesAHeldUploadWithoutEverUploading()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new TaskCanceledException("t", new TimeoutException());
        await context.Service.PublishAsync(asset, CancellationToken.None);
        context.ApiClient.UploadedItem = OurItem();

        var checkedCount = await context.Service.RecheckAwaitingVerificationAsync(CancellationToken.None);

        Assert.AreEqual(1, checkedCount);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, Delivery(context, asset).Status);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task ATitleAndAuthorMatchAloneIsNotEvidenceThatALostUploadArrived()
    {
        // The fuzzy title/author lookup finds an edition that was already in the library; only the exact upload folder is proof.
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        context.ApiClient.ExistingItemId = "li_another-edition";

        await context.Service.RecheckAsync(Delivery(context, asset).Id, CancellationToken.None, confirmPossibleDuplicate: false);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, Delivery(context, asset).Status);
        Assert.IsNull(Delivery(context, asset).ExternalItemId);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task SeveralItemsInTheUploadFolderAreHeldForReviewEvenWhenAnAdministratorConfirms()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        context.ApiClient.UploadedItem = BookMatchResult.Ambiguous(
            [new CandidateBook("li_1", "The Hobbit", "J. R. R. Tolkien"), new CandidateBook("li_2", "The Hobbit", "J. R. R. Tolkien")]);

        await context.Service.RecheckAsync(Delivery(context, asset).Id, CancellationToken.None, confirmPossibleDuplicate: true);

        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "More than one item");
        Assert.AreEqual(1, context.ApiClient.UploadCount);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry => entry.Action == "asset.match_ambiguous"));
    }

    [TestMethod]
    public async Task AnUnreadableLibraryNeverCountsAsNotFoundSoAConfirmedRetryStillDoesNotUpload()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        context.ApiClient.UploadedItemException = new HttpRequestException("Audiobookshelf is down.");

        await context.Service.RecheckAsync(Delivery(context, asset).Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, Delivery(context, asset).Status);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task OnlyAConfirmedRetryUploadsAHeldDeliveryAndOnlyAfterTheLibraryHasBeenSearched()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        context.ApiClient.UploadException = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_second", null);

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        Assert.AreEqual(1, context.ApiClient.UploadCount, "A plain Recheck never uploads.");

        var lookups = context.ApiClient.UploadedItemLookups;
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(lookups + 1, context.ApiClient.UploadedItemLookups, "The library is searched immediately before uploading again.");
        Assert.AreEqual(2, context.ApiClient.UploadCount);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual("li_second", delivery.ExternalItemId);
        Assert.AreEqual(1, context.StagingStore.Opened.Distinct().Count());
    }

    [TestMethod]
    public async Task AConfirmedRetryDeliversTheItemWhenItAppearedInTheMeantimeInsteadOfUploading()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        context.ApiClient.UploadedItem = OurItem("li_late");

        await context.Service.RecheckAsync(Delivery(context, asset).Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual("li_late", Delivery(context, asset).ExternalItemId);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task AConfirmationOnlyCountsForADeliveryThatWasHeldWhenTheRequestWasMade()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "refused", 403, "Forbidden");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Failed, delivery.Status);

        // A stale or forged confirmation against a failed delivery is just an ordinary retry: the existing-item check still runs.
        context.ApiClient.ExistingItemId = "li_already-there";
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task TwoConcurrentRetriesOfAFailedDeliveryUploadOnlyOnce()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "refused", 403, "Forbidden");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_once", null);
        context.ApiClient.UploadDelay = TimeSpan.FromMilliseconds(150);
        var before = context.ApiClient.UploadCount;

        await Task.WhenAll(
            context.Service.RecheckAsync(delivery.Id, CancellationToken.None),
            context.Service.RecheckAsync(delivery.Id, CancellationToken.None));

        Assert.AreEqual(before + 1, context.ApiClient.UploadCount);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
    }

    [TestMethod]
    public async Task TwoConcurrentConfirmedRetriesOfAHeldDeliveryUploadOnlyOnce()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        context.ApiClient.UploadException = null;
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, null, null);
        context.ApiClient.UploadDelay = TimeSpan.FromMilliseconds(150);
        var before = context.ApiClient.UploadCount;

        await Task.WhenAll(
            context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true),
            context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true));

        Assert.AreEqual(before + 1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task AnUploadLeftInFlightByACrashIsHeldForReviewAndNeverUploadedAgainByApproval()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        var leftover = new AudiobookshelfDelivery(asset.Id, Now);
        leftover.RecordUploadContext("https://abs.example", "lib1", "folder1", "The Hobbit", "J. R. R. Tolkien");
        context.Repository.Add(leftover);

        await context.Service.PublishAsync(asset, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, leftover.Status);
        StringAssert.Contains(leftover.FailureReason, "ended before Audiobookshelf's answer was recorded");
        Assert.AreEqual(0, context.ApiClient.UploadCount);

        context.ApiClient.UploadedItem = OurItem("li_after-restart");
        await context.Service.RecheckAsync(leftover.Id, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, leftover.Status);
        Assert.AreEqual(0, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task AConfirmedRetryThatCannotStartLeavesTheDeliveryHeldRatherThanSafeToRetry()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadException = new IOException("reset");
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        context.ApiClient.UploadException = null;
        context.StagingStore.ThrowOnOpen = true;

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status, "Nothing proved the first upload did not arrive.");
        StringAssert.Contains(delivery.FailureReason, "still held for review");
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    [TestMethod]
    public async Task ADeliveredDeliveryIsNeverDowngradedByARecheck()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_done", null);
        await context.Service.PublishAsync(asset, CancellationToken.None);
        var delivery = Delivery(context, asset);
        context.Settings.SetEnabled(false, null, Now);

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual("li_done", delivery.ExternalItemId);
    }

    [TestMethod]
    public async Task ABundleServerErrorIsHeldAndRepublishingTheBundleDoesNotUploadItAgain()
    {
        var context = ConfiguredContext();
        var tracks = context.CreateBundleTracks(3);
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "status 500", 500, "boom");

        await context.Service.PublishBundleAsync(tracks, CancellationToken.None);
        await context.Service.PublishBundleAsync(tracks, CancellationToken.None);

        Assert.AreEqual(1, context.ApiClient.BundleUploadCount);
        var delivery = await context.Repository.FindByBundleIdAsync(tracks[0].BundleId!.Value, CancellationToken.None);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery!.Status);
        Assert.IsTrue(tracks.All(track => track.StorageState == MediaAssetStorageState.Trusted));

        context.ApiClient.UploadedItem = OurItem("li_bundle");
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual(1, context.ApiClient.BundleUploadCount);
        Assert.IsTrue(tracks.All(track => track.StorageState == MediaAssetStorageState.Archived));
    }

    [TestMethod]
    public async Task RecheckingAnUploadThatIsStillInFlightDoesNotWaitOrUploadAgain()
    {
        var context = ConfiguredContext();
        var asset = context.CreateAsset();
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, null, null);
        context.ApiClient.UploadDelay = TimeSpan.FromMilliseconds(300);

        var publishing = context.Service.PublishAsync(asset, CancellationToken.None);
        await Task.Delay(100);
        var delivery = Delivery(context, asset);
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Uploading, delivery.Status);
        var handled = await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        await publishing;

        Assert.IsTrue(handled);
        Assert.AreEqual(1, context.ApiClient.UploadCount);
    }

    // ---- review fixes: the original upload context, a reliable identity, and other publishers --------------------------------

    /// <summary>One thing being published, either a single file or a bundle, so every rule is shown on both paths.</summary>
    private sealed class PublishSubject
    {
        private readonly TestContext _context;
        private readonly bool _bundle;

        public PublishSubject(TestContext context, bool bundle)
        {
            _context = context;
            _bundle = bundle;
            Assets = bundle ? context.CreateBundleTracks(2) : [context.CreateAsset()];
        }

        public List<MediaAsset> Assets { get; }

        public Guid SubjectId => _bundle ? Assets[0].BundleId!.Value : Assets[0].Id;

        public int UploadCount => _bundle ? _context.ApiClient.BundleUploadCount : _context.ApiClient.UploadCount;

        public AudiobookshelfDelivery? Delivery => _bundle
            ? _context.Repository.FindByBundleIdAsync(SubjectId, CancellationToken.None).GetAwaiter().GetResult()
            : _context.Repository.FindByAssetIdAsync(SubjectId, CancellationToken.None).GetAwaiter().GetResult();

        public Task PublishAsync() => _bundle
            ? _context.Service.PublishBundleAsync(Assets, CancellationToken.None)
            : _context.Service.PublishAsync(Assets[0], CancellationToken.None);

        /// <summary>A delivery as an earlier pass left it: "uploading", with or without the destination it was sent to.</summary>
        public AudiobookshelfDelivery AddLeftover(bool withContext)
        {
            var delivery = _bundle ? AudiobookshelfDelivery.ForBundle(SubjectId, Now) : new AudiobookshelfDelivery(SubjectId, Now);
            if (withContext)
            {
                delivery.RecordUploadContext("https://abs.example", "lib1", "folder1", "The Hobbit", "J. R. R. Tolkien");
            }

            _context.Repository.Add(delivery);
            return delivery;
        }

        /// <summary>Publishes while the answer is lost, so the delivery is held with what the upload was sent as recorded.</summary>
        public async Task<AudiobookshelfDelivery> HoldAsync()
        {
            _context.ApiClient.UploadException = new HttpRequestException("The response ended prematurely.", new IOException("reset"));
            await PublishAsync();
            _context.ApiClient.UploadException = null;
            var delivery = Delivery!;
            Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
            return delivery;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TheDestinationAndNameAreRecordedBeforeAnythingIsSent(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var statusDuringUpload = AudiobookshelfDeliveryStatus.Failed;
        (string?, string?, string?, string?, string?) recorded = default;
        context.ApiClient.DuringUpload = () =>
        {
            var inFlight = subject.Delivery!;
            statusDuringUpload = inFlight.Status;
            recorded = (inFlight.UploadDestination, inFlight.UploadLibraryId, inFlight.UploadFolderId,
                inFlight.UploadTitle, inFlight.UploadAuthor);
        };

        await subject.PublishAsync();

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Uploading, statusDuringUpload, "The delivery was already marked as in flight.");
        Assert.AreEqual(("https://abs.example", "lib1", "folder1", "The Hobbit", "J. R. R. Tolkien"), recorded);
        Assert.IsTrue(subject.Delivery!.HasUploadContext);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ARenamedWorkDoesNotRetargetTheRecheckOfAnUncertainUpload(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var delivery = await subject.HoldAsync();

        // The catalog now calls the work something else; the upload went out as "The Hobbit".
        context.WorkLookup.Title = "The Hobbit, or There and Back Again";
        context.WorkLookup.Author = "Tolkien, J.R.R.";
        context.ApiClient.UploadedItem = OurItem("li_original");
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        var searched = context.ApiClient.LookupIdentities.Single();
        Assert.AreEqual("The Hobbit", searched.Title);
        Assert.AreEqual("J. R. R. Tolkien", searched.Author);
        Assert.AreEqual(new AudiobookshelfUploadTarget("https://abs.example", "lib1", "folder1"), searched.Target);
        Assert.AreEqual("li_original", delivery.ExternalItemId);
        Assert.AreEqual(1, subject.UploadCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AConfirmedRetryUploadsUnderTheOriginalTitleAndAuthorEvenIfTheWorkWasRenamed(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var delivery = await subject.HoldAsync();
        context.WorkLookup.Title = "A Different Title";
        context.WorkLookup.Author = "Someone Else";

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(2, subject.UploadCount);
        Assert.AreEqual(2, context.ApiClient.UploadIdentities.Count);
        Assert.IsTrue(
            context.ApiClient.UploadIdentities.All(identity => identity is { Title: "The Hobbit", Author: "J. R. R. Tolkien" }),
            "The second upload went out as the first did, so it lands in the same folder and can be recognised there.");
    }

    [TestMethod]
    public async Task ARetryAfterACertainFailureHasSentNothingSoItStartsFreshWithTheCurrentName()
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle: false);
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(false, null, "refused", 403, "Forbidden");
        await subject.PublishAsync();
        var delivery = subject.Delivery!;
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Failed, delivery.Status);

        context.WorkLookup.Title = "The Corrected Title";
        context.ApiClient.UploadResult = new AudiobookshelfUploadResult(true, "li_new", null);
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        Assert.AreEqual("The Corrected Title", delivery.UploadTitle);
        Assert.AreEqual("The Corrected Title", context.ApiClient.UploadIdentities.Last().Title);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AChangedServerHoldsAnUncertainUploadAndNoConfirmationCanSendItThere(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var delivery = await subject.HoldAsync();
        context.ApiClient.Target = new AudiobookshelfUploadTarget("https://new-abs.example", "lib1", "folder1");

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "cannot reliably tell");
        Assert.AreEqual(1, subject.UploadCount, "Nothing was uploaded to the new server.");
        Assert.AreEqual(0, context.StagingStore.Deleted.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AChangedLibraryOrFolderHoldsAConfirmedRetryInsteadOfUploadingThere(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var delivery = await subject.HoldAsync();
        context.ApiClient.Target = new AudiobookshelfUploadTarget("https://abs.example", "another-library", "folder1");

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        StringAssert.Contains(delivery.FailureReason, "was changed after this upload was sent");
        Assert.AreEqual(1, subject.UploadCount);
        Assert.AreEqual("lib1", context.ApiClient.LookupIdentities.Last().Target.LibraryId, "The original library is the one searched.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ADeliveryRecordedBeforeTheUploadIdentityWasKeptStaysHeldAndIsNeverGuessedAt(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var legacy = subject.AddLeftover(withContext: false);
        context.ApiClient.UploadedItem = OurItem("li_would-be-a-guess");

        await context.Service.RecheckAsync(legacy.Id, CancellationToken.None);
        await context.Service.RecheckAsync(legacy.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, legacy.Status);
        StringAssert.Contains(legacy.FailureReason, "recorded before");
        Assert.IsNull(legacy.ExternalItemId);
        Assert.AreEqual(0, context.ApiClient.LookupIdentities.Count, "Today's settings and metadata are never used to look for it.");
        Assert.AreEqual(0, subject.UploadCount);
        Assert.AreEqual(0, context.StagingStore.Deleted.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EvidenceThatCannotBeTrustedNeverDeliversDeletesTheTrustedFileOrUploads(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var delivery = await subject.HoldAsync();
        context.ApiClient.Lookup = UploadedItemLookup.Undeterminable("an item at the right path does not report its folder");

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        Assert.IsNull(delivery.ExternalItemId);
        StringAssert.Contains(delivery.FailureReason, "does not report its folder");
        Assert.AreEqual(0, context.StagingStore.Deleted.Count, "The validated file is kept.");
        Assert.IsTrue(subject.Assets.All(asset => asset.StorageState == MediaAssetStorageState.Trusted));
        Assert.AreEqual(1, subject.UploadCount);
    }

    [TestMethod]
    public async Task AnUnchangedExplanationOfAHeldDeliveryIsNotSavedOrAuditedAgainOnEveryRecheck()
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle: false);
        var delivery = await subject.HoldAsync();
        context.ApiClient.Lookup = UploadedItemLookup.Undeterminable("the listing is incomplete");
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        var audited = context.Audit.Entries.Count;

        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);
        await context.Service.RecheckAsync(delivery.Id, CancellationToken.None);

        Assert.AreEqual(audited, context.Audit.Entries.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnUploadingDeliveryWhileAnotherPublisherIsActiveIsLeftAloneNotHeldAndNeverUploaded(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var inFlight = subject.AddLeftover(withContext: true);
        context.Leases.HoldElsewhere(subject.SubjectId);
        context.ApiClient.UploadedItem = OurItem("li_would-be-taken-for-ours");

        await context.Service.RecheckAsync(inFlight.Id, CancellationToken.None, confirmPossibleDuplicate: true);
        await context.Service.RecheckAwaitingVerificationAsync(CancellationToken.None);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Uploading, inFlight.Status, "Another publisher is uploading it: it is not abandoned.");
        Assert.AreEqual(0, context.ApiClient.LookupIdentities.Count);
        Assert.AreEqual(0, subject.UploadCount);
        Assert.AreEqual(0, context.StagingStore.Deleted.Count);

        // Once that publisher is gone without recording an answer, the row is provably abandoned and is held, not guessed at.
        context.Leases.ReleaseElsewhere(subject.SubjectId);
        context.ApiClient.UploadedItem = BookMatchResult.NoMatchResult;
        await context.Service.RecheckAsync(inFlight.Id, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, inFlight.Status);
        Assert.AreEqual(0, subject.UploadCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ApprovingAFileWhileAnotherPublisherIsUploadingItWaitsAndThenDecidesFromWhatItLeft(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var other = subject.AddLeftover(withContext: true);
        context.Leases.HoldElsewhere(subject.SubjectId);

        var publishing = subject.PublishAsync();
        await WaitUntilAsync(() => context.Leases.WaitingAcquires > 0);

        Assert.IsFalse(publishing.IsCompleted, "It waits for the other publisher instead of uploading alongside it.");
        Assert.AreEqual(0, subject.UploadCount);

        other.MarkDelivered("li_from-the-other-publisher", Now);
        context.Leases.ReleaseElsewhere(subject.SubjectId);
        await publishing;

        Assert.AreEqual(0, subject.UploadCount, "It saw the other publisher's result and did not upload again.");
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, other.Status);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AConfirmedRetryWaitsForAnotherPublisherAndDoesNotUploadOnceThatOneHasDelivered(bool bundle)
    {
        var context = ConfiguredContext();
        var subject = new PublishSubject(context, bundle);
        var delivery = await subject.HoldAsync();
        context.Leases.HoldElsewhere(subject.SubjectId);

        var retry = context.Service.RecheckAsync(delivery.Id, CancellationToken.None, confirmPossibleDuplicate: true);
        await WaitUntilAsync(() => context.Leases.WaitingAcquires > 0);
        Assert.IsFalse(retry.IsCompleted);
        Assert.AreEqual(1, subject.UploadCount);

        delivery.MarkDelivered("li_delivered-meanwhile", Now);
        context.Leases.ReleaseElsewhere(subject.SubjectId);
        await retry;

        Assert.AreEqual(1, subject.UploadCount);
        Assert.AreEqual("li_delivered-meanwhile", delivery.ExternalItemId);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsTrue(DateTime.UtcNow < deadline, "The condition was not reached in time.");
            await Task.Delay(5);
        }
    }

    private static TestContext ConfiguredContext()
    {
        var context = new TestContext();
        context.Settings.SetSettings("https://abs.example", null, "lib1", "folder1", null, Now);
        context.Settings.SetEnabled(true, null, Now);
        context.SettingsStore.Exists = true;
        return context;
    }

    private sealed class TestContext
    {
        public TestContext()
        {
            SettingsStore = new FakeAudiobookshelfSettingsStore(Settings);
            Repository = new FakeAudiobookshelfDeliveryRepository();
            Assets = new FakeAssetLookup();
            StagingStore = new FakeStagingStore();
            ApiClient = new FakeApiClient();
            WorkLookup = new FakeWorkLookup();
            RequestFulfillment = new FakeRequestFulfillmentStore();
            Audit = new RecordingAuditWriter();
            NotificationRepository = new RecordingNotificationRepository();

            Leases = new SharedLeaseProvider();
            Service = new AudiobookshelfPublishingService(
                SettingsStore, Repository, Assets, StagingStore, ApiClient, WorkLookup, RequestFulfillment,
                Audit, new FixedClock(),
                new NotificationService(NotificationRepository, new StubCurrentUser(), new FixedClock()),
                leases: Leases);
        }

        public SharedLeaseProvider Leases { get; }

        public AudiobookshelfSettings Settings { get; } = new(Now);

        public FakeAudiobookshelfSettingsStore SettingsStore { get; }

        public FakeAudiobookshelfDeliveryRepository Repository { get; }

        public FakeAssetLookup Assets { get; }

        public FakeStagingStore StagingStore { get; }

        public FakeApiClient ApiClient { get; }

        public FakeWorkLookup WorkLookup { get; }

        public FakeRequestFulfillmentStore RequestFulfillment { get; }

        public RecordingAuditWriter Audit { get; }

        public RecordingNotificationRepository NotificationRepository { get; }

        public AudiobookshelfPublishingService Service { get; }

        public MediaAsset CreateAsset()
        {
            var asset = new MediaAsset(
                Guid.NewGuid(),
                editionId: null,
                RequestMediaType.Audiobook,
                ".m4b",
                "My Audiobook.m4b",
                $"{Guid.NewGuid():N}.m4b",
                sizeBytes: 4096,
                sha256: new string('b', 64),
                detectedMimeType: "audio/mp4",
                associatedRequestFormatId: Guid.NewGuid(),
                sourceAcquisitionCandidateId: null,
                Now);
            // Only a Trusted asset ever reaches the publishing service in
            // production (ApprovalService transitions it before dispatching).
            asset.TransitionStorageState(MediaAssetStorageState.Processing, Now);
            asset.TransitionStorageState(MediaAssetStorageState.Trusted, Now);
            Assets.Assets[asset.Id] = asset;
            return asset;
        }

        public List<MediaAsset> CreateBundleTracks(int count)
        {
            var bundleId = Guid.NewGuid();
            var formatId = Guid.NewGuid();
            var workId = Guid.NewGuid();
            var tracks = new List<MediaAsset>();
            for (var sequence = 1; sequence <= count; sequence++)
            {
                var track = new MediaAsset(
                    workId,
                    editionId: null,
                    RequestMediaType.Audiobook,
                    ".m4b",
                    $"Track {sequence}.m4b",
                    $"{Guid.NewGuid():N}.m4b",
                    sizeBytes: 4096,
                    sha256: new string('c', 64),
                    detectedMimeType: "audio/mp4",
                    associatedRequestFormatId: formatId,
                    sourceAcquisitionCandidateId: null,
                    Now,
                    bundleId: bundleId,
                    bundleSequence: sequence,
                    bundleTrackCount: count);
                track.TransitionStorageState(MediaAssetStorageState.Processing, Now);
                track.TransitionStorageState(MediaAssetStorageState.Trusted, Now);
                Assets.Assets[track.Id] = track;
                tracks.Add(track);
            }

            return tracks;
        }
    }

    private sealed class FakeAudiobookshelfSettingsStore(AudiobookshelfSettings settings)
        : IAudiobookshelfSettingsStore
    {
        public bool Exists { get; set; }

        public Task<AudiobookshelfSettings?> FindAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Exists ? settings : null);

        public Task<AudiobookshelfSettings> GetOrCreateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(settings);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeAudiobookshelfDeliveryRepository : IAudiobookshelfDeliveryRepository
    {
        private readonly Dictionary<Guid, AudiobookshelfDelivery> _byId = [];

        public Task<AudiobookshelfDelivery?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(_byId.GetValueOrDefault(id));

        public Task<AudiobookshelfDelivery?> FindByAssetIdAsync(Guid assetId, CancellationToken cancellationToken) =>
            Task.FromResult(_byId.Values.FirstOrDefault(delivery => delivery.AssetId == assetId));

        public Task<AudiobookshelfDelivery?> FindByBundleIdAsync(Guid bundleId, CancellationToken cancellationToken) =>
            Task.FromResult(_byId.Values.FirstOrDefault(delivery => delivery.BundleId == bundleId));

        public Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListRecentAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListUnresolvedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListAwaitingVerificationIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(
                _byId.Values.Where(delivery => delivery.Status is AudiobookshelfDeliveryStatus.Verifying or AudiobookshelfDeliveryStatus.NeedsReview
                        or AudiobookshelfDeliveryStatus.Uploading)
                    .Select(delivery => delivery.Id).ToArray());

        public void Add(AudiobookshelfDelivery delivery) => _byId[delivery.Id] = delivery;

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeAssetLookup : ISecurityEvaluationRepository
    {
        public Dictionary<Guid, MediaAsset> Assets { get; } = [];

        public Task<MediaAsset?> FindAssetAsync(Guid assetId, CancellationToken cancellationToken) =>
            Task.FromResult(Assets.GetValueOrDefault(assetId));

        public Task<IReadOnlyList<MediaAsset>> FindAssetsByBundleIdAsync(Guid bundleId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MediaAsset>>(
                Assets.Values
                    .Where(asset => asset.BundleId == bundleId)
                    .OrderBy(asset => asset.BundleSequence)
                    .ToArray());

        public Task<SecurityEvaluation?> FindLatestEvaluationAsync(Guid assetId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void AddEvaluation(SecurityEvaluation evaluation) => throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeStagingStore : IAssetStagingStore
    {
        public List<(MediaAssetStorageState Zone, string StoredFilename)> Deleted { get; } = [];

        public bool ThrowOnDelete { get; set; }

        public bool ThrowOnOpen { get; set; }

        /// <summary>Every trusted file opened for upload, so a retry can be shown to reuse the same validated file.</summary>
        public List<string> Opened { get; } = [];

        public Task<StagedFile> WriteToQuarantineAsync(
            Stream content, string originalFilename, long maxSizeBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Stream> OpenAsync(
            MediaAssetStorageState zone, string storedFilename, CancellationToken cancellationToken)
        {
            Opened.Add(storedFilename);
            if (ThrowOnOpen)
            {
                throw new FileNotFoundException("The trusted file is missing.");
            }

            return Task.FromResult<Stream>(new MemoryStream([1, 2, 3]));
        }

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

    private sealed class FakeApiClient : IAudiobookshelfApiClient
    {
        public string? ExistingItemId { get; set; }

        public IReadOnlyList<CandidateBook>? AmbiguousCandidates { get; set; }

        public AudiobookshelfUploadResult UploadResult { get; set; } = new(true, "li_default", null);

        /// <summary>Thrown by the next uploads instead of answering, as a timeout or a dropped connection would.</summary>
        public Exception? UploadException { get; set; }

        /// <summary>How long an upload takes, so two requests can be in flight together.</summary>
        public TimeSpan UploadDelay { get; set; }

        /// <summary>What the exact-upload-folder lookup finds (the evidence used to reconcile an uncertain upload).</summary>
        public BookMatchResult UploadedItem { get; set; } = BookMatchResult.NoMatchResult;

        public Exception? UploadedItemException { get; set; }

        /// <summary>Runs while an upload is in flight, before Audiobookshelf answers: what the database holds at that moment.</summary>
        public Action? DuringUpload { get; set; }

        public int UploadedItemLookups { get; private set; }

        private int _uploadCount;

        public int UploadCount => _uploadCount;

        private int _bundleUploadCount;

        public int BundleUploadCount => _bundleUploadCount;

        public int LastBundleTrackCount { get; private set; }

        public Task<BookMatchResult> FindExistingItemIdAsync(
            string title, string? author, CancellationToken cancellationToken, string? acceptedLanguage = null)
        {
            if (AmbiguousCandidates is not null)
            {
                return Task.FromResult(BookMatchResult.Ambiguous(AmbiguousCandidates));
            }

            return Task.FromResult(ExistingItemId is null
                ? BookMatchResult.NoMatchResult
                : BookMatchResult.Match(new CandidateBook(ExistingItemId, title, author)));
        }

        /// <summary>Where uploads go according to the "current settings"; matches what <c>ConfiguredContext</c> saved.</summary>
        public AudiobookshelfUploadTarget? Target { get; set; } = new("https://abs.example", "lib1", "folder1");

        /// <summary>Every identity an upload was sent under (the destination, title and author that were recorded).</summary>
        public List<AudiobookshelfUploadIdentity> UploadIdentities { get; } = [];

        /// <summary>Every identity the library was searched for.</summary>
        public List<AudiobookshelfUploadIdentity> LookupIdentities { get; } = [];

        /// <summary>When set, the answer to every lookup, whatever <see cref="UploadedItem"/> says.</summary>
        public UploadedItemLookup? Lookup { get; set; }

        public Task<AudiobookshelfUploadTarget?> GetUploadTargetAsync(CancellationToken cancellationToken) => Task.FromResult(Target);

        public Task<UploadedItemLookup> FindUploadedItemAsync(AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
        {
            UploadedItemLookups++;
            LookupIdentities.Add(identity);
            if (UploadedItemException is not null)
            {
                return Task.FromException<UploadedItemLookup>(UploadedItemException);
            }

            if (Lookup is not null)
            {
                return Task.FromResult(Lookup);
            }

            if (Target?.Destination != identity.Target.Destination)
            {
                return Task.FromResult(UploadedItemLookup.Undeterminable("The server address changed after the upload was sent."));
            }

            return Task.FromResult(UploadedItem.Decision switch
            {
                BookMatchDecision.Match => UploadedItemLookup.Found(UploadedItem.MatchedId!),
                BookMatchDecision.Ambiguous => UploadedItemLookup.Ambiguous("two items"),
                _ => UploadedItemLookup.NotFound()
            });
        }

        public Task<AudiobookshelfUploadResult> UploadToTargetAsync(
            Stream content, string filename, AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
        {
            if (identity.Target != Target)
            {
                // What the real client does: a recorded destination that is no longer the configured one receives nothing.
                return Task.FromResult(new AudiobookshelfUploadResult(false, null, "The Audiobookshelf destination changed before the upload was sent."));
            }

            UploadIdentities.Add(identity);
            return UploadAsync(content, filename, identity.Title, identity.Author, cancellationToken);
        }

        public Task<AudiobookshelfUploadResult> UploadBundleToTargetAsync(
            IReadOnlyList<(Stream Content, string Filename)> tracks, AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
        {
            if (identity.Target != Target)
            {
                return Task.FromResult(new AudiobookshelfUploadResult(false, null, "The Audiobookshelf destination changed before the upload was sent."));
            }

            UploadIdentities.Add(identity);
            return UploadBundleAsync(tracks, identity.Title, identity.Author, cancellationToken);
        }

        public async Task<AudiobookshelfUploadResult> UploadAsync(
            Stream content, string filename, string title, string? author, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _uploadCount);
            DuringUpload?.Invoke();
            if (UploadDelay > TimeSpan.Zero)
            {
                await Task.Delay(UploadDelay, cancellationToken);
            }

            return UploadException is null ? UploadResult : throw UploadException;
        }

        public TimeSpan BundleUploadDelay { get; set; }

        public async Task<AudiobookshelfUploadResult> UploadBundleAsync(
            IReadOnlyList<(Stream Content, string Filename)> tracks,
            string title,
            string? author,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _bundleUploadCount);
            LastBundleTrackCount = tracks.Count;
            DuringUpload?.Invoke();
            if (BundleUploadDelay > TimeSpan.Zero)
            {
                await Task.Delay(BundleUploadDelay, cancellationToken);
            }

            return UploadException is null ? UploadResult : throw UploadException;
        }
    }

    private sealed class FakeWorkLookup : IWorkLookup
    {
        /// <summary>What the catalog says today; a test changes these to show that an uncertain upload is not retargeted by it.</summary>
        public string Title { get; set; } = "The Hobbit";

        public string? Author { get; set; } = "J. R. R. Tolkien";

        public Task<WorkSummary?> FindAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<WorkSummary?>(new WorkSummary(workId, Title, Author, []));
    }

    /// <summary>
    /// Leases for a process that shares its publish lease with others: a subject can be marked as held by "another publisher", which
    /// is what an upload running in a different process looks like from here.
    /// </summary>
    private sealed class SharedLeaseProvider : IPublishLeaseProvider
    {
        private readonly ProcessPublishLeaseProvider _inner = new();
        private readonly HashSet<Guid> _heldElsewhere = [];

        public int WaitingAcquires { get; private set; }

        public void HoldElsewhere(Guid subjectId) => _heldElsewhere.Add(subjectId);

        public void ReleaseElsewhere(Guid subjectId) => _heldElsewhere.Remove(subjectId);

        public async Task<IAsyncDisposable> AcquireAsync(Guid subjectId, CancellationToken cancellationToken)
        {
            while (_heldElsewhere.Contains(subjectId))
            {
                WaitingAcquires++;
                await Task.Delay(10, cancellationToken);
            }

            return await _inner.AcquireAsync(subjectId, cancellationToken);
        }

        public Task<IAsyncDisposable?> TryAcquireAsync(Guid subjectId, CancellationToken cancellationToken) =>
            _heldElsewhere.Contains(subjectId) ? Task.FromResult<IAsyncDisposable?>(null) : _inner.TryAcquireAsync(subjectId, cancellationToken);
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

    private sealed class FakeRequestFulfillmentStore : IBookRequestFulfillmentStore
    {
        public Dictionary<Guid, BookRequest> Requests { get; } = [];

        public Task<BookRequest?> FindByFormatIdAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
            Task.FromResult(Requests.GetValueOrDefault(requestFormatId));
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public Guid? UserId => null;

        public string? DisplayName => null;
    }

    /// <summary>Records what would have been written, without a real store behind it.</summary>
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
