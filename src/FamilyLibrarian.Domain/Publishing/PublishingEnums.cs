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

public enum AudiobookshelfDeliveryStatus
{
    Uploading = 1,
    Verifying = 2,
    Delivered = 3,
    Failed = 4
}
