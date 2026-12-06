using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

public sealed partial class CwaSettingsService
{
    public async Task<CwaCommandResult> SetConnectionSettingsAsync(
        string? baseUrl, string? publicUrl, CancellationToken cancellationToken)
    {
        if (!IsSiteUrl(baseUrl) || (!string.IsNullOrWhiteSpace(publicUrl) && !IsSiteUrl(publicUrl)))
        {
            return CwaCommandResult.Invalid("Enter an absolute HTTP or HTTPS site root URL without credentials, query or fragment; do not add /opds.");
        }
        var settings = await store.GetOrCreateAsync(cancellationToken);
        ApplySection(settings, baseUrl: baseUrl!.TrimEnd('/'), publicUrl: publicUrl?.TrimEnd('/'), connection: true);
        return await SaveSectionAsync(settings, "connection", cancellationToken);
    }

    public async Task<CwaCommandResult> SetIngestSettingsAsync(
        CwaIngestTestConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(configuration.TransportMode) || !Enum.IsDefined(configuration.SftpAuthenticationMode))
        {
            return CwaCommandResult.Invalid("The transport or SFTP authentication mode is not valid.");
        }
        if (GetDeliveryConfigurationError(configuration.TransportMode, configuration.LocalIngestPath,
            configuration.SftpHost, configuration.SftpPort, configuration.SftpUsername,
            configuration.SftpIngestPath) is { } error)
        {
            return CwaCommandResult.Invalid(error);
        }
        var settings = await store.GetOrCreateAsync(cancellationToken);
        settings.SetSettings(configuration.TransportMode, configuration.LocalIngestPath, configuration.SftpHost,
            configuration.SftpPort, configuration.SftpUsername, configuration.SftpIngestPath,
            configuration.SftpAuthenticationMode, settings.OpdsBaseUrl, settings.PublicUrl,
            settings.OpdsUsername, settings.EreaderServiceAccountUsername, currentUser.UserId, clock.UtcNow);
        if (configuration.TransportMode == CwaTransportMode.Sftp)
        {
            if (configuration.SftpAuthenticationMode == CwaSftpAuthenticationMode.Password)
            {
                ApplySectionSecret(configuration.SftpPassword, SftpPasswordPurpose, settings.SetSftpPassword);
            }
            else
            {
                ApplySectionSecret(configuration.SftpPrivateKey, SftpPrivateKeyPurpose, settings.SetSftpPrivateKey);
                ApplySectionSecret(configuration.SftpPassphrase, SftpPassphrasePurpose, settings.SetSftpPassphrase);
            }
            if (!string.IsNullOrWhiteSpace(configuration.TrustedSftpHostKeyFingerprint) &&
                configuration.TrustedSftpHostKeyFingerprint != settings.SftpHostKeyFingerprint)
            {
                settings.TrustSftpHostKey(configuration.TrustedSftpHostKeyFingerprint, currentUser.UserId, clock.UtcNow);
            }
        }
        return await SaveSectionAsync(settings, "ingest", cancellationToken);
    }

    public async Task<CwaCommandResult> SetOpdsSettingsAsync(
        string? username, string? password, CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        ApplySection(settings, username: username, opds: true);
        ApplySectionSecret(password, OpdsPasswordPurpose, settings.SetOpdsPassword);
        return await SaveSectionAsync(settings, "opds", cancellationToken);
    }

    public async Task<CwaCommandResult> SetEreaderSettingsAsync(
        string? username, string? password, CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        ApplySection(settings, username: username, ereader: true);
        ApplySectionSecret(password, EreaderServiceAccountPasswordPurpose, settings.SetEreaderServiceAccountPassword);
        return await SaveSectionAsync(settings, "kindle", cancellationToken);
    }

    public async Task<CwaCommandResult> SetEreaderEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        if (enabled)
        {
            if (!ToStatus(settings).IsEreaderDeliveryConfigured)
            {
                return CwaCommandResult.Invalid("Save the CWA connection and Kindle service account username and password first.");
            }
            var result = await TestCapabilityAsync(CwaCapability.Ereader, cancellationToken);
            if (!result.Outcome.Succeeded)
            {
                return CwaCommandResult.Invalid($"Kindle stayed off. {result.Outcome.Message}");
            }
        }
        settings.SetEreaderDeliveryEnabled(enabled, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(enabled ? AuditActions.PublishingDestinationEnabled : AuditActions.PublishingDestinationDisabled,
            AuditSubjectTypes.PublishingDestination, "cwa-kindle", new { Enabled = enabled }, cancellationToken);
        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    public async Task<CwaConnectionTestResult> TestCapabilityAsync(CwaCapability capability, CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        var result = await TestSavedCapabilityAsync(settings, capability, cancellationToken);
        if (capability != CwaCapability.Ereader && !result.Succeeded)
        {
            settings.RecordTestResult(false, result.Message, currentUser.UserId, clock.UtcNow);
        }
        await store.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(AuditActions.PublishingDestinationTested, AuditSubjectTypes.PublishingDestination,
            "cwa", new { Capability = capability.ToString(), result.Succeeded }, cancellationToken);
        return new(await StatusAsync(settings, cancellationToken), result);
    }

    private async Task<ConnectionTestOutcome> TestSavedCapabilityAsync(
        CwaSettings settings, CwaCapability capability, CancellationToken cancellationToken)
    {
        ConnectionTestOutcome result;
        if (capability == CwaCapability.Ereader)
        {
            var password = settings.HasEreaderServiceAccountPassword
                ? protector.Unprotect(EreaderServiceAccountPasswordPurpose, settings.ProtectedEreaderServiceAccountPassword!,
                    settings.EreaderServiceAccountPasswordFormatVersion)
                : null;
            if (!ToStatus(settings).IsEreaderDeliveryConfigured || password is null || ereaderSessionClient is null)
            {
                result = new(false, "Save the CWA connection and Kindle service account username and password first. Re-enter the password if it can no longer be decrypted.");
            }
            else
            {
                var login = await ereaderSessionClient.TestLoginAsync(settings, settings.EreaderServiceAccountUsername!, password, cancellationToken);
                result = new(login.Succeeded, login.Succeeded
                    ? "Service sign-in passed. Send permissions, CWA outgoing mail, Amazon approval and device receipt still need a real-book check."
                    : login.Message);
            }
        }
        else if (capability == CwaCapability.Opds && string.IsNullOrWhiteSpace(settings.OpdsBaseUrl))
        {
            result = new(false, "Save the shared CWA connection first. OPDS has not been checked.");
        }
        else
        {
            result = await connectionTester.TestAsync(settings,
                capability == CwaCapability.Ingest ? CwaConnectionTestTarget.Ingest : CwaConnectionTestTarget.Opds, cancellationToken);
        }
        settings.RecordCapabilityTest(capability, result.Succeeded, result.Message, currentUser.UserId, clock.UtcNow,
            result.Readiness?.Connection, result.Readiness?.LibraryAccess);
        return result;
    }

    /// <summary>
    /// The administrator's explicit write probe of the saved ingest settings: a temporary file is written into the ingest
    /// folder and removed again. Nothing else ever runs this -- saving, enabling, the periodic health check and opening the
    /// page all use the read-only ingest check -- and it needs no enabled destination.
    /// </summary>
    public async Task<CwaConnectionTestResult> TestIngestWriteAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetOrCreateAsync(cancellationToken);
        ConnectionTestOutcome outcome;
        if (GetIngestConfigurationError(settings) is { } configurationError)
        {
            outcome = new ConnectionTestOutcome(false, configurationError);
        }
        else
        {
            outcome = await connectionTester.TestAsync(settings, CwaConnectionTestTarget.IngestWriteProbe, cancellationToken);
            var readiness = outcome.Readiness;
            var write = readiness?.UploadPermission ??
                (outcome.Succeeded ? PublishingCheckResult.Passed : PublishingCheckResult.Unverified);
            // A write that worked keeps only its cleanup warning: the rest of the message would describe the whole probe, and a
            // saved result with no warning is what lets the readiness list say the file was removed.
            var recorded = write == PublishingCheckResult.Passed ? readiness?.UploadCleanupWarning : outcome.Message;
            settings.RecordIngestWriteProbe(write, recorded, currentUser.UserId, clock.UtcNow);

            // The probe also had to reach and open the folder. When it could not, the saved ingest check is wrong to go on
            // saying it works, so that failure is recorded as the ingest check's own; a refused write is not one.
            if (readiness is not null &&
                (readiness.Connection != PublishingCheckResult.Passed || readiness.LibraryAccess != PublishingCheckResult.Passed))
            {
                settings.RecordCapabilityTest(CwaCapability.Ingest, false, outcome.Message, currentUser.UserId,
                    clock.UtcNow, readiness.Connection, readiness.LibraryAccess);
                settings.RecordTestResult(false, outcome.Message, currentUser.UserId, clock.UtcNow);
            }
        }

        await store.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(AuditActions.PublishingDestinationTested, AuditSubjectTypes.PublishingDestination,
            "cwa", new { Destination = "cwa", Capability = "IngestWriteProbe", outcome.Succeeded }, cancellationToken);
        return new(await StatusAsync(settings, cancellationToken), outcome);
    }

    private void ApplySection(CwaSettings settings, string? baseUrl = null, string? publicUrl = null,
        string? username = null, bool connection = false, bool opds = false, bool ereader = false) =>
        settings.SetSettings(settings.TransportMode, settings.LocalIngestPath, settings.SftpHost, settings.SftpPort,
            settings.SftpUsername, settings.SftpIngestPath, settings.SftpAuthenticationMode,
            connection ? baseUrl : settings.OpdsBaseUrl, connection ? publicUrl : settings.PublicUrl,
            opds ? username : settings.OpdsUsername, ereader ? username : settings.EreaderServiceAccountUsername,
            currentUser.UserId, clock.UtcNow);

    private void ApplySectionSecret(string? value, string purpose,
        Action<string, int, string?, Guid?, DateTimeOffset> apply)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            apply(protector.Protect(purpose, value), protector.FormatVersion,
                purpose == SftpPrivateKeyPurpose ? BuildHint(value) : null, currentUser.UserId, clock.UtcNow);
        }
    }

    private async Task<CwaCommandResult> SaveSectionAsync(CwaSettings settings, string section, CancellationToken cancellationToken)
    {
        await store.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(AuditActions.PublishingDestinationSettingsChanged, AuditSubjectTypes.PublishingDestination,
            "cwa", new { Section = section }, cancellationToken);
        return CwaCommandResult.Success(await StatusAsync(settings, cancellationToken));
    }

    private static bool IsSiteUrl(string? value) => Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        !uri.AbsolutePath.TrimEnd('/').EndsWith("/opds", StringComparison.OrdinalIgnoreCase);
}
