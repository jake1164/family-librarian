namespace FamilyLibrarian.Domain.Publishing;

/// <summary>
/// Administrator-managed configuration for the CWA (Calibre-Web-Automated)
/// ebook-library destination.
/// </summary>
/// <remarks>
/// One row, created on first configuration — there is exactly one CWA
/// destination in this deployment, not a registry of many. Every secret field
/// follows <c>ProviderSetting</c>'s shape (protected value + format version +
/// last-4-chars hint + set-at) independently, since this entity holds more
/// than one secret: an SFTP private key, its optional passphrase, and the
/// OPDS catalog password. None of these are ever returned to the client —
/// only their hints and set-at timestamps are.
/// </remarks>
public sealed class CwaSettings
{
    private CwaSettings()
    {
    }

    public CwaSettings(DateTimeOffset createdAtUtc)
    {
        Id = Guid.NewGuid();
        IsEnabled = false;
        TransportMode = CwaTransportMode.Local;
        SftpAuthenticationMode = CwaSftpAuthenticationMode.PrivateKey;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public bool IsEnabled { get; private set; }

    public bool IsEreaderDeliveryEnabled { get; private set; }

    public DateTimeOffset? IngestLastTestedAtUtc { get; private set; }
    public bool? IngestLastTestSucceeded { get; private set; }
    public string? IngestLastTestMessage { get; private set; }

    /// <summary>
    /// The separate results behind the last ingest check: whether the transport could be reached and signed in to, and
    /// whether the configured ingest folder could be opened. Neither says anything about permission to add files.
    /// </summary>
    public PublishingCheckResult? IngestConnectionResult { get; private set; }

    public PublishingCheckResult? IngestFolderAccessResult { get; private set; }

    /// <summary>
    /// The outcome of an explicitly requested write probe, recorded apart from the ingest check because only an
    /// administrator's own request ever writes to the ingest folder. Null until one has been run for the saved settings.
    /// </summary>
    public PublishingCheckResult? IngestWriteResult { get; private set; }

    public DateTimeOffset? IngestWriteTestedAtUtc { get; private set; }

    public string? IngestWriteMessage { get; private set; }
    public DateTimeOffset? OpdsLastTestedAtUtc { get; private set; }
    public bool? OpdsLastTestSucceeded { get; private set; }
    public string? OpdsLastTestMessage { get; private set; }
    public DateTimeOffset? EreaderLastTestedAtUtc { get; private set; }
    public bool? EreaderLastTestSucceeded { get; private set; }
    public string? EreaderLastTestMessage { get; private set; }

    public CwaTransportMode TransportMode { get; private set; }

    public string? LocalIngestPath { get; private set; }

    public string? SftpHost { get; private set; }

    public int? SftpPort { get; private set; }

    public string? SftpUsername { get; private set; }

    public string? SftpIngestPath { get; private set; }

    public CwaSftpAuthenticationMode SftpAuthenticationMode { get; private set; }

    public string? ProtectedSftpPrivateKey { get; private set; }

    public int SftpPrivateKeyFormatVersion { get; private set; }

    public string? SftpPrivateKeyHint { get; private set; }

    public DateTimeOffset? SftpPrivateKeySetAtUtc { get; private set; }

    public string? ProtectedSftpPassphrase { get; private set; }

    public int SftpPassphraseFormatVersion { get; private set; }

    public string? SftpPassphraseHint { get; private set; }

    public DateTimeOffset? SftpPassphraseSetAtUtc { get; private set; }

    public string? ProtectedSftpPassword { get; private set; }

    public int SftpPasswordFormatVersion { get; private set; }

    public string? SftpPasswordHint { get; private set; }

    public DateTimeOffset? SftpPasswordSetAtUtc { get; private set; }

    public string? SftpHostKeyFingerprint { get; private set; }

    public DateTimeOffset? SftpHostKeyTrustedAtUtc { get; private set; }

    public string? OpdsBaseUrl { get; private set; }

    /// <summary>
    /// The browser-reachable CWA URL shown to family members (the nav "CWA
    /// library" link and each owned book's deep link) -- <c>null</c> falls
    /// back to <see cref="OpdsBaseUrl"/>. Distinct because <see cref="OpdsBaseUrl"/>
    /// is what Family Librarian's own backend connects to and, in a
    /// containerized deployment, is routinely a Docker-internal hostname
    /// (e.g. <c>http://cwa:8083</c>) a family member's browser cannot resolve.
    /// </summary>
    public string? PublicUrl { get; private set; }

    public string? OpdsUsername { get; private set; }

    public string? ProtectedOpdsPassword { get; private set; }

    public int OpdsPasswordFormatVersion { get; private set; }

    public string? OpdsPasswordHint { get; private set; }

    public DateTimeOffset? OpdsPasswordSetAtUtc { get; private set; }

    /// <summary>
    /// The dedicated CWA account Family Librarian signs in as to invoke CWA's
    /// own e-reader "send to device" web route on a family member's behalf --
    /// independent of the OPDS catalog credential above, and independent of
    /// whether ingest/OPDS are enabled, since it is a separate capability.
    /// </summary>
    public string? EreaderServiceAccountUsername { get; private set; }

    public string? ProtectedEreaderServiceAccountPassword { get; private set; }

    public int EreaderServiceAccountPasswordFormatVersion { get; private set; }

    public string? EreaderServiceAccountPasswordHint { get; private set; }

    public DateTimeOffset? EreaderServiceAccountPasswordSetAtUtc { get; private set; }

    public DateTimeOffset? LastTestedAtUtc { get; private set; }

    public bool? LastTestSucceeded { get; private set; }

    public string? LastTestMessage { get; private set; }

    public Guid? UpdatedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    public bool HasSftpPrivateKey => !string.IsNullOrEmpty(ProtectedSftpPrivateKey);

    public bool HasSftpPassphrase => !string.IsNullOrEmpty(ProtectedSftpPassphrase);

    public bool HasSftpPassword => !string.IsNullOrEmpty(ProtectedSftpPassword);

    public bool HasOpdsPassword => !string.IsNullOrEmpty(ProtectedOpdsPassword);

    public bool HasEreaderServiceAccountPassword => !string.IsNullOrEmpty(ProtectedEreaderServiceAccountPassword);

    public void SetEnabled(bool isEnabled, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        IsEnabled = isEnabled;
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetEreaderDeliveryEnabled(bool enabled, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        IsEreaderDeliveryEnabled = enabled;
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetSettings(
        CwaTransportMode transportMode,
        string? localIngestPath,
        string? sftpHost,
        int? sftpPort,
        string? sftpUsername,
        string? sftpIngestPath,
        CwaSftpAuthenticationMode sftpAuthenticationMode,
        string? opdsBaseUrl,
        string? publicUrl,
        string? opdsUsername,
        string? ereaderServiceAccountUsername,
        Guid? actorUserId,
        DateTimeOffset updatedAtUtc)
    {
        var normalizedSftpHost = Trim(sftpHost);
        var sftpEndpointChanged = !string.Equals(SftpHost, normalizedSftpHost, StringComparison.OrdinalIgnoreCase)
            || SftpPort != sftpPort;

        var ingestChanged = TransportMode != transportMode || LocalIngestPath != Trim(localIngestPath) ||
            SftpHost != normalizedSftpHost || SftpPort != sftpPort || SftpUsername != Trim(sftpUsername) ||
            SftpIngestPath != Trim(sftpIngestPath) || SftpAuthenticationMode != sftpAuthenticationMode;
        var opdsChanged = OpdsBaseUrl != Trim(opdsBaseUrl) || OpdsUsername != Trim(opdsUsername);
        if (ingestChanged)
        {
            ResetCapabilityTest(CwaCapability.Ingest);
        }
        if (opdsChanged)
        {
            ResetCapabilityTest(CwaCapability.Opds);
        }
        if (OpdsBaseUrl != Trim(opdsBaseUrl) || EreaderServiceAccountUsername != Trim(ereaderServiceAccountUsername))
        {
            ResetCapabilityTest(CwaCapability.Ereader);
        }

        TransportMode = transportMode;
        LocalIngestPath = Trim(localIngestPath);
        SftpHost = normalizedSftpHost;
        SftpPort = sftpPort;
        SftpUsername = Trim(sftpUsername);
        SftpIngestPath = Trim(sftpIngestPath);
        SftpAuthenticationMode = sftpAuthenticationMode;
        OpdsBaseUrl = Trim(opdsBaseUrl);
        PublicUrl = Trim(publicUrl);
        OpdsUsername = Trim(opdsUsername);
        EreaderServiceAccountUsername = Trim(ereaderServiceAccountUsername);
        if (sftpEndpointChanged)
        {
            ClearSftpHostKeyTrust();
        }

        if (ingestChanged || opdsChanged) ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetSftpPrivateKey(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        RequireProtectedValue(protectedValue);
        ProtectedSftpPrivateKey = protectedValue;
        SftpPrivateKeyFormatVersion = formatVersion;
        SftpPrivateKeyHint = hint;
        SftpPrivateKeySetAtUtc = updatedAtUtc;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearSftpPrivateKey(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedSftpPrivateKey = null;
        SftpPrivateKeyFormatVersion = 0;
        SftpPrivateKeyHint = null;
        SftpPrivateKeySetAtUtc = null;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetSftpPassphrase(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        RequireProtectedValue(protectedValue);
        ProtectedSftpPassphrase = protectedValue;
        SftpPassphraseFormatVersion = formatVersion;
        SftpPassphraseHint = hint;
        SftpPassphraseSetAtUtc = updatedAtUtc;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearSftpPassphrase(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedSftpPassphrase = null;
        SftpPassphraseFormatVersion = 0;
        SftpPassphraseHint = null;
        SftpPassphraseSetAtUtc = null;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetSftpPassword(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        RequireProtectedValue(protectedValue);
        ProtectedSftpPassword = protectedValue;
        SftpPasswordFormatVersion = formatVersion;
        SftpPasswordHint = hint;
        SftpPasswordSetAtUtc = updatedAtUtc;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearSftpPassword(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedSftpPassword = null;
        SftpPasswordFormatVersion = 0;
        SftpPasswordHint = null;
        SftpPasswordSetAtUtc = null;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void TrustSftpHostKey(string fingerprint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            throw new ArgumentException("An SSH host-key fingerprint is required.", nameof(fingerprint));
        }

        SftpHostKeyFingerprint = fingerprint.Trim();
        SftpHostKeyTrustedAtUtc = updatedAtUtc;
        ResetCapabilityTest(CwaCapability.Ingest);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetOpdsPassword(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        RequireProtectedValue(protectedValue);
        ProtectedOpdsPassword = protectedValue;
        OpdsPasswordFormatVersion = formatVersion;
        OpdsPasswordHint = hint;
        OpdsPasswordSetAtUtc = updatedAtUtc;
        ResetCapabilityTest(CwaCapability.Opds);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearOpdsPassword(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedOpdsPassword = null;
        OpdsPasswordFormatVersion = 0;
        OpdsPasswordHint = null;
        OpdsPasswordSetAtUtc = null;
        ResetCapabilityTest(CwaCapability.Opds);
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetEreaderServiceAccountPassword(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        RequireProtectedValue(protectedValue);
        ProtectedEreaderServiceAccountPassword = protectedValue;
        EreaderServiceAccountPasswordFormatVersion = formatVersion;
        EreaderServiceAccountPasswordHint = hint;
        EreaderServiceAccountPasswordSetAtUtc = updatedAtUtc;
        ResetCapabilityTest(CwaCapability.Ereader);
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearEreaderServiceAccountPassword(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedEreaderServiceAccountPassword = null;
        EreaderServiceAccountPasswordFormatVersion = 0;
        EreaderServiceAccountPasswordHint = null;
        EreaderServiceAccountPasswordSetAtUtc = null;
        ResetCapabilityTest(CwaCapability.Ereader);
        Touch(actorUserId, updatedAtUtc);
    }

    public void RecordTestResult(bool succeeded, string? message, Guid? actorUserId, DateTimeOffset testedAtUtc)
    {
        LastTestedAtUtc = testedAtUtc;
        LastTestSucceeded = succeeded;
        LastTestMessage = Truncate(message, 512);
        Touch(actorUserId, testedAtUtc);
    }

    public void RecordCapabilityTest(CwaCapability capability, bool succeeded, string? message,
        Guid? actorUserId, DateTimeOffset testedAtUtc,
        PublishingCheckResult? connection = null, PublishingCheckResult? folderAccess = null)
    {
        switch (capability)
        {
            case CwaCapability.Ingest:
                IngestLastTestedAtUtc = testedAtUtc;
                IngestLastTestSucceeded = succeeded;
                IngestLastTestMessage = Truncate(message, 512);
                IngestConnectionResult = connection;
                IngestFolderAccessResult = folderAccess;
                break;
            case CwaCapability.Opds:
                OpdsLastTestedAtUtc = testedAtUtc;
                OpdsLastTestSucceeded = succeeded;
                OpdsLastTestMessage = Truncate(message, 512);
                break;
            case CwaCapability.Ereader:
                EreaderLastTestedAtUtc = testedAtUtc;
                EreaderLastTestSucceeded = succeeded;
                EreaderLastTestMessage = Truncate(message, 512);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(capability));
        }
        Touch(actorUserId, testedAtUtc);
    }

    /// <summary>
    /// Records an administrator-requested write probe. It deliberately leaves the ingest check alone: a probe that wrote
    /// a file is evidence about permission to write, not about whether the saved settings are reachable. For a passed
    /// result <paramref name="message"/> is only the cleanup warning (the probe file may remain), and is null when removal was
    /// confirmed; for any other result it explains why permission was not shown.
    /// </summary>
    public void RecordIngestWriteProbe(PublishingCheckResult result, string? message, Guid? actorUserId,
        DateTimeOffset testedAtUtc)
    {
        IngestWriteResult = result;
        IngestWriteTestedAtUtc = testedAtUtc;
        IngestWriteMessage = Truncate(message, 512);
        Touch(actorUserId, testedAtUtc);
    }

    private void ResetCapabilityTest(CwaCapability capability)
    {
        switch (capability)
        {
            case CwaCapability.Ingest:
                IngestLastTestedAtUtc = null; IngestLastTestSucceeded = null; IngestLastTestMessage = null;
                IngestConnectionResult = null; IngestFolderAccessResult = null;
                IngestWriteResult = null; IngestWriteTestedAtUtc = null; IngestWriteMessage = null;
                break;
            case CwaCapability.Opds:
                OpdsLastTestedAtUtc = null; OpdsLastTestSucceeded = null; OpdsLastTestMessage = null;
                break;
            case CwaCapability.Ereader:
                EreaderLastTestedAtUtc = null; EreaderLastTestSucceeded = null; EreaderLastTestMessage = null;
                break;
        }
    }

    private void ResetTestResult()
    {
        LastTestedAtUtc = null;
        LastTestSucceeded = null;
        LastTestMessage = null;
    }

    private void ClearSftpHostKeyTrust()
    {
        SftpHostKeyFingerprint = null;
        SftpHostKeyTrustedAtUtc = null;
    }

    private void Touch(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = updatedAtUtc;
    }

    private static void RequireProtectedValue(string protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            throw new ArgumentException("A protected value is required.", nameof(protectedValue));
        }
    }

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Truncate(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= maxLength ? value : value[..maxLength];
}
