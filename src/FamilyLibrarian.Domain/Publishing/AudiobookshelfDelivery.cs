namespace FamilyLibrarian.Domain.Publishing;

/// <summary>
/// One attempt to publish an approved audiobook <c>MediaAsset</c> to
/// Audiobookshelf.
/// </summary>
/// <remarks>
/// Family Librarian retains the trusted source asset regardless of this
/// record's outcome. Every transition here is coordinator-driven (see
/// <c>AudiobookshelfPublishingService</c>), never automatic/background.
/// </remarks>
public sealed class AudiobookshelfDelivery
{
    private AudiobookshelfDelivery()
    {
    }

    public AudiobookshelfDelivery(Guid assetId, DateTimeOffset createdAtUtc)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentException("An asset ID is required.", nameof(assetId));
        }

        Id = Guid.NewGuid();
        AssetId = assetId;
        Status = AudiobookshelfDeliveryStatus.Uploading;
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>One delivery attempt for every track of a multi-file bundle together.</summary>
    public static AudiobookshelfDelivery ForBundle(Guid bundleId, DateTimeOffset createdAtUtc)
    {
        if (bundleId == Guid.Empty)
        {
            throw new ArgumentException("A bundle ID is required.", nameof(bundleId));
        }

        return new AudiobookshelfDelivery
        {
            Id = Guid.NewGuid(),
            BundleId = bundleId,
            Status = AudiobookshelfDeliveryStatus.Uploading,
            CreatedAtUtc = createdAtUtc
        };
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid? AssetId { get; private set; }

    /// <summary>Set instead of <see cref="AssetId"/> for a multi-file bundle delivery.</summary>
    public Guid? BundleId { get; private set; }

    public AudiobookshelfDeliveryStatus Status { get; private set; }

    /// <summary>The Audiobookshelf library item id (e.g. <c>li_...</c>), once known.</summary>
    public string? ExternalItemId { get; private set; }

    public string? FailureReason { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public uint Version { get; private set; }

    /// <summary>The Audiobookshelf server the upload was sent to (normalized, credential-free); null until an upload is about to be sent.</summary>
    public string? UploadDestination { get; private set; }

    public string? UploadLibraryId { get; private set; }

    public string? UploadFolderId { get; private set; }

    /// <summary>The title the upload was sent under, which names its folder in Audiobookshelf. Later changes to the work do not alter it.</summary>
    public string? UploadTitle { get; private set; }

    public string? UploadAuthor { get; private set; }

    /// <summary>
    /// True when everything needed to find this upload again is known. False for a delivery recorded before this was kept, or
    /// one that was never sent: such a delivery must not be matched against today's settings or metadata.
    /// </summary>
    public bool HasUploadContext =>
        !string.IsNullOrWhiteSpace(UploadDestination) && !string.IsNullOrWhiteSpace(UploadLibraryId) &&
        !string.IsNullOrWhiteSpace(UploadFolderId) && !string.IsNullOrWhiteSpace(UploadTitle);

    /// <summary>
    /// Remembers where and as what an upload is about to be sent. Called before the first byte goes out, so a lost answer can
    /// always be traced to the destination and folder it was really sent to.
    /// </summary>
    public void RecordUploadContext(string destination, string libraryId, string folderId, string title, string? author)
    {
        if (string.IsNullOrWhiteSpace(destination) || string.IsNullOrWhiteSpace(libraryId) ||
            string.IsNullOrWhiteSpace(folderId) || string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("A destination, library, folder and title are required.");
        }

        UploadDestination = destination;
        UploadLibraryId = libraryId;
        UploadFolderId = folderId;
        UploadTitle = title;
        UploadAuthor = string.IsNullOrWhiteSpace(author) ? null : author;
    }

    public void MarkVerifying()
    {
        Status = AudiobookshelfDeliveryStatus.Verifying;
        FailureReason = null;
    }

    public void MarkDelivered(string externalItemId, DateTimeOffset atUtc)
    {
        if (string.IsNullOrWhiteSpace(externalItemId))
        {
            throw new ArgumentException("An external item ID is required.", nameof(externalItemId));
        }

        Status = AudiobookshelfDeliveryStatus.Delivered;
        ExternalItemId = externalItemId.Trim();
        FailureReason = null;
        CompletedAtUtc = atUtc;
    }

    public void MarkFailed(string reason, DateTimeOffset atUtc)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("A failure reason is required.", nameof(reason));
        }

        Status = AudiobookshelfDeliveryStatus.Failed;
        FailureReason = Truncate(reason, 2000);
        CompletedAtUtc = atUtc;
    }

    /// <summary>
    /// The upload may have reached Audiobookshelf but the answer was lost or cannot be trusted, so nothing may be uploaded
    /// again until the library is checked for the item (or an administrator confirms). Unlike <see cref="MarkFailed"/>, which
    /// says the upload definitely did not happen, this keeps the delivery out of the safe-to-retry state.
    /// </summary>
    public void MarkNeedsReview(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("A reason is required.", nameof(reason));
        }

        Status = AudiobookshelfDeliveryStatus.NeedsReview;
        FailureReason = Truncate(reason, 2000);
        CompletedAtUtc = null;
    }

    /// <summary>Used by a Recheck that retries the whole upload after a prior failure.</summary>
    public void ResetForRetry()
    {
        Status = AudiobookshelfDeliveryStatus.Uploading;
        FailureReason = null;
        CompletedAtUtc = null;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
