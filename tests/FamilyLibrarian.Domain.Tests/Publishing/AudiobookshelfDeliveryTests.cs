using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Domain.Tests.Publishing;

[TestClass]
public sealed class AudiobookshelfDeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ANewDeliveryStartsUploading()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Uploading, delivery.Status);
        Assert.IsNull(delivery.CompletedAtUtc);
    }

    [TestMethod]
    public void AnEmptyAssetIdIsRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new AudiobookshelfDelivery(Guid.Empty, Now));
    }

    [TestMethod]
    public void MarkDeliveredRequiresAnExternalItemId()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);

        Assert.ThrowsExactly<ArgumentException>(() => delivery.MarkDelivered(" ", Now));
    }

    [TestMethod]
    public void MarkDeliveredRecordsTheItemIdAndCompletion()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);
        delivery.MarkVerifying();

        delivery.MarkDelivered("li_abc123", Now.AddMinutes(1));

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.AreEqual("li_abc123", delivery.ExternalItemId);
        Assert.AreEqual(Now.AddMinutes(1), delivery.CompletedAtUtc);
        Assert.IsNull(delivery.FailureReason);
    }

    [TestMethod]
    public void MarkFailedRequiresAReason()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);

        Assert.ThrowsExactly<ArgumentException>(() => delivery.MarkFailed(string.Empty, Now));
    }

    [TestMethod]
    public void ResetForRetryClearsFailureAndCompletion()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);
        delivery.MarkFailed("upload error", Now.AddMinutes(1));

        delivery.ResetForRetry();

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Uploading, delivery.Status);
        Assert.IsNull(delivery.FailureReason);
        Assert.IsNull(delivery.CompletedAtUtc);
    }

    [TestMethod]
    public void MarkNeedsReviewHoldsTheDeliveryOutOfTheSafeToRetryStateAndKeepsTheReason()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);
        delivery.MarkFailed("earlier", Now);

        delivery.MarkNeedsReview("The answer was lost.");

        Assert.AreEqual(AudiobookshelfDeliveryStatus.NeedsReview, delivery.Status);
        Assert.AreEqual("The answer was lost.", delivery.FailureReason);
        Assert.IsNull(delivery.CompletedAtUtc, "A held delivery is not finished.");
    }

    [TestMethod]
    public void MarkNeedsReviewRequiresAReasonAndBoundsIt()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);

        Assert.ThrowsExactly<ArgumentException>(() => delivery.MarkNeedsReview(" "));
        delivery.MarkNeedsReview(new string('x', 5000));
        Assert.AreEqual(2000, delivery.FailureReason!.Length);
    }

    [TestMethod]
    public void AHeldDeliveryCanBeDeliveredOnceTheItemIsFoundAndResetForAConfirmedRetry()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);
        delivery.MarkNeedsReview("held");
        delivery.ResetForRetry();
        Assert.AreEqual(AudiobookshelfDeliveryStatus.Uploading, delivery.Status);

        delivery.MarkNeedsReview("held again");
        delivery.MarkDelivered("li_found", Now);

        Assert.AreEqual(AudiobookshelfDeliveryStatus.Delivered, delivery.Status);
        Assert.IsNull(delivery.FailureReason);
    }

    [TestMethod]
    public void ADeliveryHasNoUploadContextUntilOneIsRecordedAndThenKeepsItThroughEveryTransition()
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);
        Assert.IsFalse(delivery.HasUploadContext, "An older or never-sent delivery cannot be matched against today's settings.");

        delivery.RecordUploadContext("https://abs.example", "lib1", "folder1", "The Hobbit", " ");
        delivery.MarkNeedsReview("held");
        delivery.ResetForRetry();

        Assert.IsTrue(delivery.HasUploadContext);
        Assert.AreEqual("https://abs.example", delivery.UploadDestination);
        Assert.AreEqual("lib1", delivery.UploadLibraryId);
        Assert.AreEqual("folder1", delivery.UploadFolderId);
        Assert.AreEqual("The Hobbit", delivery.UploadTitle);
        Assert.IsNull(delivery.UploadAuthor, "A blank author is no author.");
    }

    [TestMethod]
    [DataRow("", "lib", "folder", "title")]
    [DataRow("https://abs.example", " ", "folder", "title")]
    [DataRow("https://abs.example", "lib", "", "title")]
    [DataRow("https://abs.example", "lib", "folder", " ")]
    public void AnIncompleteUploadContextIsRefusedRatherThanStoredAsAGuess(string destination, string library, string folder, string title)
    {
        var delivery = new AudiobookshelfDelivery(Guid.NewGuid(), Now);

        Assert.ThrowsExactly<ArgumentException>(() => delivery.RecordUploadContext(destination, library, folder, title, null));
        Assert.IsFalse(delivery.HasUploadContext);
    }
}
