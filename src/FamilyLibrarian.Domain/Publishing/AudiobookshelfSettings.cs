namespace FamilyLibrarian.Domain.Publishing;

/// <summary>
/// Administrator-managed configuration for the Audiobookshelf delivery
/// destination. One row, created on first configuration.
/// </summary>
public sealed class AudiobookshelfSettings
{
    private AudiobookshelfSettings()
    {
    }

    public AudiobookshelfSettings(DateTimeOffset createdAtUtc)
    {
        Id = Guid.NewGuid();
        IsEnabled = false;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public bool IsEnabled { get; private set; }

    public string? BaseUrl { get; private set; }

    /// <summary>
    /// The browser-reachable Audiobookshelf URL shown to family members (the
    /// nav "Audiobookshelf" link and each owned item's deep link) -- <c>null</c>
    /// falls back to <see cref="BaseUrl"/>. Distinct because <see cref="BaseUrl"/>
    /// is what Family Librarian's own backend connects to and, in a
    /// containerized deployment, is routinely a Docker-internal hostname
    /// (e.g. <c>http://abs:80</c>) a family member's browser cannot resolve.
    /// </summary>
    public string? PublicUrl { get; private set; }

    public string? LibraryId { get; private set; }

    public string? FolderId { get; private set; }

    public string? ProtectedApiToken { get; private set; }

    public int ApiTokenFormatVersion { get; private set; }

    public string? ApiTokenHint { get; private set; }

    public DateTimeOffset? ApiTokenSetAtUtc { get; private set; }

    public DateTimeOffset? LastTestedAtUtc { get; private set; }

    public bool? LastTestSucceeded { get; private set; }

    public string? LastTestMessage { get; private set; }

    /// <summary>
    /// The separate results of the last test: reaching Audiobookshelf with the token, reading the configured library, and
    /// whether the account is allowed to upload. <c>null</c> until a test has run. A passing read says nothing about upload
    /// permission, so that check is recorded on its own and may be <see cref="PublishingCheckResult.Unverified"/>.
    /// </summary>
    public PublishingCheckResult? LastConnectionResult { get; private set; }

    public PublishingCheckResult? LastLibraryAccessResult { get; private set; }

    public PublishingCheckResult? LastUploadPermissionResult { get; private set; }

    public Guid? UpdatedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    public bool HasApiToken => !string.IsNullOrEmpty(ProtectedApiToken);

    public void SetEnabled(bool isEnabled, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        IsEnabled = isEnabled;
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetSettings(
        string? baseUrl,
        string? publicUrl,
        string? libraryId,
        string? folderId,
        Guid? actorUserId,
        DateTimeOffset updatedAtUtc)
    {
        BaseUrl = Trim(baseUrl);
        PublicUrl = Trim(publicUrl);
        LibraryId = Trim(libraryId);
        FolderId = Trim(folderId);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetApiToken(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            throw new ArgumentException("A protected value is required.", nameof(protectedValue));
        }

        ProtectedApiToken = protectedValue;
        ApiTokenFormatVersion = formatVersion;
        ApiTokenHint = hint;
        ApiTokenSetAtUtc = updatedAtUtc;
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearApiToken(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedApiToken = null;
        ApiTokenFormatVersion = 0;
        ApiTokenHint = null;
        ApiTokenSetAtUtc = null;
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void RecordTestResult(
        bool succeeded,
        string? message,
        Guid? actorUserId,
        DateTimeOffset testedAtUtc,
        PublishingCheckResult? connection = null,
        PublishingCheckResult? libraryAccess = null,
        PublishingCheckResult? uploadPermission = null)
    {
        LastTestedAtUtc = testedAtUtc;
        LastTestSucceeded = succeeded;
        LastTestMessage = Truncate(message, 512);
        LastConnectionResult = connection;
        LastLibraryAccessResult = libraryAccess;
        LastUploadPermissionResult = uploadPermission;
        Touch(actorUserId, testedAtUtc);
    }

    private void ResetTestResult()
    {
        LastTestedAtUtc = null;
        LastTestSucceeded = null;
        LastTestMessage = null;
        LastConnectionResult = null;
        LastLibraryAccessResult = null;
        LastUploadPermissionResult = null;
    }

    private void Touch(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = updatedAtUtc;
    }

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Truncate(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= maxLength ? value : value[..maxLength];
}
