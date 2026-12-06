using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>The administrative commands behind the CWA settings panel, mirroring <c>ProviderAdminService</c>'s shape.</summary>
public sealed partial class CwaSettingsService(
    ICwaSettingsStore store,
    ICredentialProtector protector,
    ICwaConnectionTester connectionTester,
    IAuditWriter audit,
    ICurrentUser currentUser,
    IClock clock,
    ICwaEreaderSessionClient? ereaderSessionClient = null,
    ILibraryImportRepository? imports = null)
{
    private const string SftpPrivateKeyPurpose = PublishingSecretPurposes.CwaSftpPrivateKey;
    private const string SftpPassphrasePurpose = PublishingSecretPurposes.CwaSftpPassphrase;
    private const string SftpPasswordPurpose = PublishingSecretPurposes.CwaSftpPassword;
    private const string OpdsPasswordPurpose = PublishingSecretPurposes.CwaOpdsPassword;
    private const string EreaderServiceAccountPasswordPurpose = PublishingSecretPurposes.CwaEreaderServiceAccountPassword;

    public async Task<CwaStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var settings = await store.FindAsync(cancellationToken);
        return await StatusAsync(settings, cancellationToken);
    }

    /// <summary>The settings plus how the most recent real publish went, which no connection test can tell.</summary>
    private async Task<CwaStatus> StatusAsync(CwaSettings? settings, CancellationToken cancellationToken)
    {
        var latest = imports is null ? null : await imports.FindLatestOutcomeAsync(cancellationToken);
        return ToStatus(settings) with { LatestPublishOutcome = latest };
    }

    /// <summary>
    /// Whether a user may request an Ebook right now: CWA enabled and passing
    /// the same configuration bar <see cref="SetEnabledAsync"/> already
    /// requires to turn it on. Returns the reason when not ready, or
    /// <see langword="null"/> when ready.
    /// </summary>
    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        (await store.FindAsync(cancellationToken))?.IsEnabled == true;

    public async Task<string?> GetRequestReadinessErrorAsync(CancellationToken cancellationToken)
    {
        var settings = await store.FindAsync(cancellationToken);
        if (settings is null || !settings.IsEnabled)
        {
            return "CWA is not enabled.";
        }

        return GetConfigurationError(settings);
    }

    public async Task<CwaCommandResult> SetEnabledAsync(
        bool isEnabled, CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        if (isEnabled)
        {
            if (GetRequirementError(settings) is { } requirementError)
            {
                return CwaCommandResult.Invalid(requirementError);
            }

            // Enabling needs a passing test of the saved settings. When none is recorded, run it here rather than
            // making the administrator find and press a separate button first.
            if (settings.LastTestSucceeded != true)
            {
                var test = await TestConnectionAsync(CwaConnectionTestTarget.All, cancellationToken);
                if (!test.Outcome.Succeeded)
                {
                    return CwaCommandResult.Invalid($"CWA stayed off. The connection test failed: {test.Outcome.Message}");
                }
            }
        }

        settings.SetEnabled(isEnabled, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            isEnabled ? AuditActions.PublishingDestinationEnabled : AuditActions.PublishingDestinationDisabled,
            AuditSubjectTypes.PublishingDestination,
            "cwa",
            new { Destination = "cwa", Enabled = isEnabled },
            cancellationToken);

        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    public async Task<CwaCommandResult> SetSettingsAsync(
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
        CancellationToken cancellationToken)
    {
        if (transportMode == CwaTransportMode.Local && string.IsNullOrWhiteSpace(localIngestPath))
        {
            return CwaCommandResult.Invalid(
                "A local ingest path is required for the Local transport.");
        }

        if (transportMode == CwaTransportMode.Sftp &&
            (string.IsNullOrWhiteSpace(sftpHost) || string.IsNullOrWhiteSpace(sftpUsername) ||
                string.IsNullOrWhiteSpace(sftpIngestPath)))
        {
            return CwaCommandResult.Invalid(
                "An SFTP host, username, and ingest path are required for the SFTP transport.");
        }

        if (sftpPort is <= 0 or > 65_535)
        {
            return CwaCommandResult.Invalid("The SFTP port must be between 1 and 65535.");
        }

        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.SetSettings(
            transportMode, localIngestPath, sftpHost, sftpPort, sftpUsername, sftpIngestPath,
            sftpAuthenticationMode, opdsBaseUrl, publicUrl, opdsUsername, ereaderServiceAccountUsername,
            currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.PublishingDestinationSettingsChanged,
            AuditSubjectTypes.PublishingDestination,
            "cwa",
            new { Destination = "cwa" },
            cancellationToken);

        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    public Task<CwaCommandResult> SetSftpPrivateKeyAsync(
        string privateKeyPem, CancellationToken cancellationToken) =>
        SetSecretAsync(
            privateKeyPem,
            SftpPrivateKeyPurpose,
            (settings, protectedValue, formatVersion, hint, actor, at) =>
                settings.SetSftpPrivateKey(protectedValue, formatVersion, hint, actor, at),
            cancellationToken);

    public async Task<CwaCommandResult> ClearSftpPrivateKeyAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.ClearSftpPrivateKey(currentUser.UserId, clock.UtcNow);
        return await SaveAndAuditSecretClearedAsync(settings, cancellationToken);
    }

    public Task<CwaCommandResult> SetSftpPassphraseAsync(
        string passphrase, CancellationToken cancellationToken) =>
        SetSecretAsync(
            passphrase,
            SftpPassphrasePurpose,
            (settings, protectedValue, formatVersion, hint, actor, at) =>
                settings.SetSftpPassphrase(protectedValue, formatVersion, hint, actor, at),
            cancellationToken);

    public async Task<CwaCommandResult> ClearSftpPassphraseAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.ClearSftpPassphrase(currentUser.UserId, clock.UtcNow);
        return await SaveAndAuditSecretClearedAsync(settings, cancellationToken);
    }

    public Task<CwaCommandResult> SetSftpPasswordAsync(
        string password, CancellationToken cancellationToken) =>
        SetSecretAsync(
            password,
            SftpPasswordPurpose,
            (settings, protectedValue, formatVersion, hint, actor, at) =>
                settings.SetSftpPassword(protectedValue, formatVersion, null, actor, at),
            cancellationToken);

    public async Task<CwaCommandResult> ClearSftpPasswordAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.ClearSftpPassword(currentUser.UserId, clock.UtcNow);
        return await SaveAndAuditSecretClearedAsync(settings, cancellationToken);
    }

    public async Task<CwaCommandResult> TrustSftpHostKeyAsync(
        string fingerprint, CancellationToken cancellationToken)
    {
        var trimmed = fingerprint?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return CwaCommandResult.Invalid("An SSH host-key fingerprint is required.");
        }

        var settings = await store.GetOrCreateAsync(cancellationToken);
        if (settings.TransportMode != CwaTransportMode.Sftp || string.IsNullOrWhiteSpace(settings.SftpHost))
        {
            return CwaCommandResult.Invalid("Configure an SFTP host before trusting its host key.");
        }

        settings.TrustSftpHostKey(trimmed, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.PublishingDestinationSettingsChanged,
            AuditSubjectTypes.PublishingDestination,
            "cwa",
            new { Destination = "cwa", Field = "sftp-host-key" },
            cancellationToken);

        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    public Task<CwaCommandResult> SetOpdsPasswordAsync(
        string password, CancellationToken cancellationToken) =>
        SetSecretAsync(
            password,
            OpdsPasswordPurpose,
            (settings, protectedValue, formatVersion, hint, actor, at) =>
                settings.SetOpdsPassword(protectedValue, formatVersion, null, actor, at),
            cancellationToken);

    public async Task<CwaCommandResult> ClearOpdsPasswordAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.ClearOpdsPassword(currentUser.UserId, clock.UtcNow);
        return await SaveAndAuditSecretClearedAsync(settings, cancellationToken);
    }

    public Task<CwaCommandResult> SetEreaderServiceAccountPasswordAsync(
        string password, CancellationToken cancellationToken) =>
        SetSecretAsync(
            password,
            EreaderServiceAccountPasswordPurpose,
            (settings, protectedValue, formatVersion, hint, actor, at) =>
                settings.SetEreaderServiceAccountPassword(protectedValue, formatVersion, null, actor, at),
            cancellationToken);

    public async Task<CwaCommandResult> ClearEreaderServiceAccountPasswordAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.ClearEreaderServiceAccountPassword(currentUser.UserId, clock.UtcNow);
        return await SaveAndAuditSecretClearedAsync(settings, cancellationToken);
    }

    public async Task<CwaConnectionTestResult> TestConnectionAsync(
        CwaConnectionTestTarget target,
        CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        ConnectionTestOutcome outcome;
        if (target == CwaConnectionTestTarget.All)
        {
            var ingest = await TestSavedCapabilityAsync(settings, CwaCapability.Ingest, cancellationToken);
            var opds = await TestSavedCapabilityAsync(settings, CwaCapability.Opds, cancellationToken);
            outcome = new ConnectionTestOutcome(ingest.Succeeded && opds.Succeeded,
                $"Ingest: {ingest.Message} OPDS: {opds.Message}",
                ingest.RequiresSftpHostKeyTrust, ingest.SftpHostKeyFingerprint, ingest.Readiness);
            settings.RecordTestResult(outcome.Succeeded, outcome.Message, currentUser.UserId, clock.UtcNow);
        }
        else
        {
            outcome = await TestSavedCapabilityAsync(settings,
                target == CwaConnectionTestTarget.Ingest ? CwaCapability.Ingest : CwaCapability.Opds, cancellationToken);
            if (!outcome.Succeeded)
            {
                settings.RecordTestResult(false, outcome.Message, currentUser.UserId, clock.UtcNow);
            }
        }
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.PublishingDestinationTested,
            AuditSubjectTypes.PublishingDestination,
            "cwa",
            new { Destination = "cwa", Target = target.ToString(), outcome.Succeeded },
            cancellationToken);

        return new CwaConnectionTestResult(await StatusAsync(settings, cancellationToken), outcome);
    }

    /// <summary>
    /// Tests the delivery values currently in the administrator's form without
    /// changing the persisted destination, credential, host-key trust, audit
    /// trail, or last-test status.
    /// </summary>
    public async Task<ConnectionTestOutcome> TestIngestConnectionAsync(
        CwaIngestTestConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (GetDeliveryConfigurationError(
                configuration.TransportMode,
                configuration.LocalIngestPath,
                configuration.SftpHost,
                configuration.SftpPort,
                configuration.SftpUsername,
                configuration.SftpIngestPath) is { } error)
        {
            return new ConnectionTestOutcome(false, error);
        }

        var persisted = await store.FindAsync(cancellationToken);
        var candidate = new CwaSettings(clock.UtcNow);
        candidate.SetSettings(
            configuration.TransportMode,
            configuration.LocalIngestPath,
            configuration.SftpHost,
            configuration.SftpPort,
            configuration.SftpUsername,
            configuration.SftpIngestPath,
            configuration.SftpAuthenticationMode,
            null,
            null,
            null,
            null,
            currentUser.UserId,
            clock.UtcNow);

        if (configuration.TransportMode == CwaTransportMode.Sftp)
        {
            ApplyTestCredential(candidate, persisted, configuration);
            if (!string.IsNullOrWhiteSpace(configuration.TrustedSftpHostKeyFingerprint))
            {
                candidate.TrustSftpHostKey(
                    configuration.TrustedSftpHostKeyFingerprint,
                    currentUser.UserId,
                    clock.UtcNow);
            }
        }

        return await connectionTester.TestAsync(candidate, CwaConnectionTestTarget.Ingest, cancellationToken);
    }

    /// <summary>
    /// Tests the OPDS search values currently in the administrator's form
    /// without changing persisted configuration, credentials, audit state, or
    /// last-test status.
    /// </summary>
    public async Task<ConnectionTestOutcome> TestOpdsConnectionAsync(
        CwaOpdsTestConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration.OpdsBaseUrl))
        {
            return new ConnectionTestOutcome(false, "An OPDS base URL is required for an OPDS test.");
        }

        var persisted = await store.FindAsync(cancellationToken);
        var candidate = new CwaSettings(clock.UtcNow);
        candidate.SetSettings(
            CwaTransportMode.Local,
            null,
            null,
            null,
            null,
            null,
            CwaSftpAuthenticationMode.PrivateKey,
            configuration.OpdsBaseUrl,
            null,
            configuration.OpdsUsername,
            null,
            currentUser.UserId,
            clock.UtcNow);

        if (!string.IsNullOrWhiteSpace(configuration.OpdsPassword))
        {
            candidate.SetOpdsPassword(
                protector.Protect(OpdsPasswordPurpose, configuration.OpdsPassword),
                protector.FormatVersion,
                null,
                currentUser.UserId,
                clock.UtcNow);
        }
        else if (persisted?.HasOpdsPassword == true)
        {
            candidate.SetOpdsPassword(
                persisted.ProtectedOpdsPassword!,
                persisted.OpdsPasswordFormatVersion,
                null,
                currentUser.UserId,
                clock.UtcNow);
        }

        return await connectionTester.TestAsync(candidate, CwaConnectionTestTarget.Opds, cancellationToken);
    }

    private async Task<CwaCommandResult> SetSecretAsync(
        string plaintext,
        string purpose,
        Action<CwaSettings, string, int, string?, Guid?, DateTimeOffset> apply,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return CwaCommandResult.Invalid("A value is required.");
        }

        var settings = await store.GetOrCreateAsync(cancellationToken);
        apply(
            settings,
            protector.Protect(purpose, plaintext),
            protector.FormatVersion,
            BuildHint(plaintext),
            currentUser.UserId,
            clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.PublishingDestinationSecretSet,
            AuditSubjectTypes.PublishingDestination,
            "cwa",
            new { Destination = "cwa", Field = purpose },
            cancellationToken);

        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    private async Task<CwaCommandResult> SaveAndAuditSecretClearedAsync(
        CwaSettings settings, CancellationToken cancellationToken)
    {
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.PublishingDestinationSecretCleared,
            AuditSubjectTypes.PublishingDestination,
            "cwa",
            new { Destination = "cwa" },
            cancellationToken);

        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    private static CwaStatus ToStatus(CwaSettings? settings) => settings is null
        ? new CwaStatus(false, CwaTransportMode.Local, null, null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, false, null, null, false, null, null,
            false, null, null, null, null, null, null, null, false, null, null,
            null, false, null, null, null, null, null)
        : new CwaStatus(
            settings.IsEnabled,
            settings.TransportMode,
            settings.LocalIngestPath,
            settings.SftpHost,
            settings.SftpPort,
            settings.SftpUsername,
            settings.SftpIngestPath,
            settings.SftpAuthenticationMode,
            settings.HasSftpPrivateKey,
            settings.SftpPrivateKeyHint,
            settings.SftpPrivateKeySetAtUtc,
            settings.HasSftpPassphrase,
            settings.SftpPassphraseHint,
            settings.SftpPassphraseSetAtUtc,
            settings.HasSftpPassword,
            null,
            settings.SftpPasswordSetAtUtc,
            settings.SftpHostKeyFingerprint,
            settings.SftpHostKeyTrustedAtUtc,
            settings.OpdsBaseUrl,
            settings.PublicUrl,
            settings.OpdsUsername,
            settings.HasOpdsPassword,
            null,
            settings.OpdsPasswordSetAtUtc,
            settings.EreaderServiceAccountUsername,
            settings.HasEreaderServiceAccountPassword,
            null,
            settings.EreaderServiceAccountPasswordSetAtUtc,
            settings.LastTestedAtUtc,
            settings.LastTestSucceeded,
            settings.LastTestMessage,
            settings.IsEreaderDeliveryEnabled,
            new(settings.IngestLastTestedAtUtc, settings.IngestLastTestSucceeded, settings.IngestLastTestMessage),
            new(settings.OpdsLastTestedAtUtc, settings.OpdsLastTestSucceeded, settings.OpdsLastTestMessage),
            new(settings.EreaderLastTestedAtUtc, settings.EreaderLastTestSucceeded, settings.EreaderLastTestMessage),
            settings.IngestConnectionResult,
            settings.IngestFolderAccessResult,
            settings.IngestWriteResult,
            settings.IngestWriteTestedAtUtc,
            settings.IngestWriteMessage);

    private static string? GetDeliveryConfigurationError(
        CwaTransportMode transportMode,
        string? localIngestPath,
        string? sftpHost,
        int? sftpPort,
        string? sftpUsername,
        string? sftpIngestPath)
    {
        if (transportMode == CwaTransportMode.Local && string.IsNullOrWhiteSpace(localIngestPath))
        {
            return "A local ingest path is required for the Local transport.";
        }

        if (transportMode == CwaTransportMode.Sftp &&
            (string.IsNullOrWhiteSpace(sftpHost) || string.IsNullOrWhiteSpace(sftpUsername) ||
                string.IsNullOrWhiteSpace(sftpIngestPath)))
        {
            return "An SFTP host, username, and ingest path are required for the SFTP transport.";
        }

        return sftpPort is <= 0 or > 65_535 ? "The SFTP port must be between 1 and 65535." : null;
    }

    private void ApplyTestCredential(
        CwaSettings candidate,
        CwaSettings? persisted,
        CwaIngestTestConfiguration configuration)
    {
        if (configuration.SftpAuthenticationMode == CwaSftpAuthenticationMode.Password)
        {
            if (!string.IsNullOrWhiteSpace(configuration.SftpPassword))
            {
                candidate.SetSftpPassword(
                    protector.Protect(SftpPasswordPurpose, configuration.SftpPassword),
                    protector.FormatVersion,
                    null,
                    currentUser.UserId,
                    clock.UtcNow);
            }
            else if (persisted?.HasSftpPassword == true)
            {
                candidate.SetSftpPassword(
                    persisted.ProtectedSftpPassword!,
                    persisted.SftpPasswordFormatVersion,
                    null,
                    currentUser.UserId,
                    clock.UtcNow);
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(configuration.SftpPrivateKey))
        {
            candidate.SetSftpPrivateKey(
                protector.Protect(SftpPrivateKeyPurpose, configuration.SftpPrivateKey),
                protector.FormatVersion,
                null,
                currentUser.UserId,
                clock.UtcNow);
        }
        else if (persisted?.HasSftpPrivateKey == true)
        {
            candidate.SetSftpPrivateKey(
                persisted.ProtectedSftpPrivateKey!,
                persisted.SftpPrivateKeyFormatVersion,
                null,
                currentUser.UserId,
                clock.UtcNow);
        }

        if (!string.IsNullOrWhiteSpace(configuration.SftpPassphrase))
        {
            candidate.SetSftpPassphrase(
                protector.Protect(SftpPassphrasePurpose, configuration.SftpPassphrase),
                protector.FormatVersion,
                null,
                currentUser.UserId,
                clock.UtcNow);
        }
        else if (persisted?.HasSftpPassphrase == true)
        {
            candidate.SetSftpPassphrase(
                persisted.ProtectedSftpPassphrase!,
                persisted.SftpPassphraseFormatVersion,
                null,
                currentUser.UserId,
                clock.UtcNow);
        }
    }

    private static string? GetConfigurationError(CwaSettings settings)
    {
        if (GetRequirementError(settings) is { } requirementError)
        {
            return requirementError;
        }

        // LastTestSucceeded is reset by changes to ingest or OPDS, so this is specifically "a successful
        // test for the *currently saved* configuration," not a stale pass from
        // before the last edit.
        if (settings.LastTestSucceeded != true)
        {
            return "Test the connection (ingest and OPDS) and confirm it succeeds before enabling CWA. " +
                   "An ingest or OPDS settings change since the last test invalidates it.";
        }

        return null;
    }

    /// <summary>What must be saved before a connection test is worth running.</summary>
    private static string? GetRequirementError(CwaSettings settings)
    {
        var ingestError = GetIngestConfigurationError(settings);
        if (ingestError is not null)
        {
            return ingestError;
        }

        // docs/01 §12.1.1: the OPDS catalog connection is required in every CWA
        // deployment, independent of ingest transport -- ownership lookup and
        // post-ingest verification depend on it even when the ingest transport
        // works perfectly. Enabling CWA with a working ingest transport and no
        // (or untested) OPDS connection was a known gap: ownership lookup and
        // post-ingest correlation would silently return "not found" forever.
        if (string.IsNullOrWhiteSpace(settings.OpdsBaseUrl))
        {
            return "An OPDS catalog URL is required before enabling CWA, independent of the ingest " +
                   "transport -- ownership lookup and post-ingest verification depend on it.";
        }

        return null;
    }

    private static string? GetIngestConfigurationError(CwaSettings settings)
    {
        if (settings.TransportMode == CwaTransportMode.Local)
        {
            return string.IsNullOrWhiteSpace(settings.LocalIngestPath)
                ? "A local ingest path is required before enabling CWA."
                : null;
        }

        if (string.IsNullOrWhiteSpace(settings.SftpHost) ||
            string.IsNullOrWhiteSpace(settings.SftpUsername) ||
            string.IsNullOrWhiteSpace(settings.SftpIngestPath))
        {
            return "An SFTP host, username, and ingest path are required before enabling CWA.";
        }

        if (string.IsNullOrWhiteSpace(settings.SftpHostKeyFingerprint))
        {
            return "Test the SFTP connection and explicitly trust its SSH host key before enabling CWA.";
        }

        return settings.SftpAuthenticationMode switch
        {
            CwaSftpAuthenticationMode.Password when !settings.HasSftpPassword =>
                "An SFTP password is required before enabling CWA.",
            CwaSftpAuthenticationMode.PrivateKey when !settings.HasSftpPrivateKey =>
                "An SFTP private key is required before enabling CWA.",
            _ => null
        };
    }

    private static string? BuildHint(string value) => value.Length <= 4 ? null : value[^4..];
}

public sealed record CwaCommandResult(PublishingCommandOutcome Outcome, CwaStatus? Status, string? Error)
{
    public static CwaCommandResult Success(CwaStatus status) => new(PublishingCommandOutcome.Success, status, null);

    public static CwaCommandResult Invalid(string error) => new(PublishingCommandOutcome.Invalid, null, error);
}

public sealed record CwaConnectionTestResult(CwaStatus Status, ConnectionTestOutcome Outcome);

public enum PublishingCommandOutcome
{
    Success,
    Invalid
}
