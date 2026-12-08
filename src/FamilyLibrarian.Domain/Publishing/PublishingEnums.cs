namespace FamilyLibrarian.Domain.Publishing;

public enum CwaCapability
{
    Ingest = 1,
    Opds = 2,
    Ereader = 3
}

public enum CwaTransportMode
{
    Local = 1,
    Sftp = 2
}

/// <summary>
/// The credential used for the CWA SFTP account. Both choices are SSH
/// authentication methods; the transport is encrypted in either case.
/// </summary>
public enum CwaSftpAuthenticationMode
{
    PrivateKey = 1,
    Password = 2
}

/// <summary>
/// A lean status set for a synchronous-handoff, manual-recheck workflow — not
/// the fuller Pending/Staging/Importing/Verifying/Available/Failed/Cancelled
/// machine sketched in the architecture docs. There is exactly one CWA
/// destination in this deployment, so that generality is not needed yet.
/// </summary>
public enum LibraryImportStatus
{
    Publishing = 1,
    AwaitingVerification = 2,
    Available = 3,
    Failed = 4
}

/// <summary>
/// Where an Audiobookshelf delivery stands. <see cref="Failed"/> means the upload definitely did not happen, so
/// publishing again is safe. <see cref="NeedsReview"/> means the upload may have reached Audiobookshelf but the answer
/// was lost or could not be trusted (a timeout, a dropped connection, a server error), so nothing may be uploaded again
/// until the library has been checked for the item or an administrator has decided.
/// </summary>
public enum AudiobookshelfDeliveryStatus
{
    Uploading = 1,
    Verifying = 2,
    Delivered = 3,
    Failed = 4,
    NeedsReview = 5
}

/// <summary>
/// The outcome of one named publishing-readiness check. <see cref="Unverified"/> is deliberate: it is what a check says
/// when no reliable read-only evidence exists, and it must never be shown as passed.
/// </summary>
public enum PublishingCheckResult
{
    Passed = 1,
    Failed = 2,
    Unverified = 3
}
