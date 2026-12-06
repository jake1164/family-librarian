using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Application.Providers;

/// <summary>The administrative commands behind the External Providers panel — register, configure, test, remove.</summary>
public sealed class ExternalProviderAdminService(
    IExternalProviderStore store,
    ICredentialProtector protector,
    IExternalProviderClient client,
    IAuditWriter audit,
    ICurrentUser currentUser,
    IClock clock)
{
    public async Task<IReadOnlyList<ExternalProviderStatus>> ListAsync(CancellationToken cancellationToken) =>
        (await store.ListAsync(cancellationToken)).Select(ToStatus).ToArray();

    public async Task<ExternalProviderCommandResult> CreateAsync(
        string providerId, string displayName, string baseUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(providerId) || providerId.Length > 64)
        {
            return ExternalProviderCommandResult.Invalid("Choose a short provider id.");
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return ExternalProviderCommandResult.Invalid("Enter a valid http(s) base URL.");
        }

        if (await store.FindByProviderIdAsync(providerId, cancellationToken) is not null)
        {
            return ExternalProviderCommandResult.Invalid("That provider id is already registered.");
        }

        var provider = new ExternalProvider(providerId, displayName, baseUrl, clock.UtcNow);
        store.Add(provider);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderCreated, AuditSubjectTypes.ExternalProvider, provider.Id.ToString(),
            new { provider.ProviderId }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> SetEnabledAsync(
        Guid id, bool isEnabled, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        provider.SetEnabled(isEnabled, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            isEnabled ? AuditActions.ExternalProviderEnabled : AuditActions.ExternalProviderDisabled,
            AuditSubjectTypes.ExternalProvider, id.ToString(), new { provider.ProviderId }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> SetRecheckScheduleAsync(
        Guid id, ProviderRecheckSchedule schedule, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        provider.SetRecheckSchedule(schedule, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderRecheckScheduleChanged, AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId, Schedule = schedule.ToString() }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    /// <summary>
    /// Sets how many candidates unattended acquisition may download and fail
    /// to verify for one format before the request waits for a librarian.
    /// </summary>
    /// <remarks>
    /// An administrator who knows a source is metered sets this to 1, which
    /// spends one download and then reviews. Family Librarian cannot read a
    /// provider's own remaining allowance (protocol v2 §8 keeps quota the
    /// provider's business), so this setting is the only honest bound.
    /// </remarks>
    public async Task<ExternalProviderCommandResult> SetAutomaticAttemptLimitAsync(
        Guid id, int limit, CancellationToken cancellationToken)
    {
        if (limit is < ExternalProvider.MinimumAutomaticAttemptLimit or > ExternalProvider.MaximumAutomaticAttemptLimit)
        {
            return ExternalProviderCommandResult.Invalid(
                $"The automatic attempt limit must be between {ExternalProvider.MinimumAutomaticAttemptLimit} " +
                $"and {ExternalProvider.MaximumAutomaticAttemptLimit}.");
        }

        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        provider.SetAutomaticAttemptLimit(limit, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderAutomaticAttemptLimitChanged,
            AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId, Limit = limit }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    /// <summary>
    /// Records whether a source's job history can be relied on (a restore from a backup, or the work since the snapshot
    /// having been reconciled). Nothing is released by this: it only decides whether a "no job exists" answer about a lost
    /// request may settle a withdrawal.
    /// </summary>
    public async Task<ExternalProviderCommandResult> SetHistoryContinuityAsync(
        Guid id, bool intact, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        var changed = intact
            ? provider.ConfirmHistoryIntact(currentUser.UserId, clock.UtcNow)
            : provider.DoubtHistory("An administrator restored this source from a backup.", currentUser.UserId, clock.UtcNow);
        if (changed)
        {
            await store.SaveChangesAsync(cancellationToken);
            await audit.WriteAsync(
                AuditActions.ExternalProviderHistoryContinuityChanged,
                AuditSubjectTypes.ExternalProvider, id.ToString(),
                new { provider.ProviderId, Intact = intact }, cancellationToken);
        }

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    /// <summary>
    /// Allows, or stops, supervised searches of one source (docs/04 §6). Turning it on requires the source to declare
    /// <c>fallback-search</c>; another source would ignore the request's flag and run an ordinary search.
    /// </summary>
    public async Task<ExternalProviderCommandResult> SetFallbackSearchAsync(
        Guid id, bool enabled, int graceMinutes, CancellationToken cancellationToken)
    {
        if (graceMinutes is < ExternalProvider.MinimumInconclusiveSourceGraceMinutes
            or > ExternalProvider.MaximumInconclusiveSourceGraceMinutes)
        {
            return ExternalProviderCommandResult.Invalid(
                $"The grace period must be between {ExternalProvider.MinimumInconclusiveSourceGraceMinutes} and " +
                $"{ExternalProvider.MaximumInconclusiveSourceGraceMinutes} minutes.");
        }

        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        if (enabled && !Acquisition.ProviderInteractionFeatures.SupportsFallbackSearch(provider))
        {
            return ExternalProviderCommandResult.Invalid(
                "This source does not offer supervised searches. Test its connection if it was recently updated.");
        }

        provider.SetFallbackSearch(enabled, graceMinutes, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderFallbackSearchChanged,
            AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId, Enabled = enabled, GraceMinutes = graceMinutes }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> SetConfidenceLevelsAsync(
        Guid id, ProviderConfidenceLevel level, ProviderConfidenceLevel? ebook,
        ProviderConfidenceLevel? audiobook, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(level) || ebook is { } ebookLevel && !Enum.IsDefined(ebookLevel) ||
            audiobook is { } audioLevel && !Enum.IsDefined(audioLevel))
            return ExternalProviderCommandResult.Invalid("Choose Strict, Standard, or Liberal for each confidence level.");

        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null) return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        provider.SetConfidenceLevels(level, ebook, audiobook, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(AuditActions.ExternalProviderConfidenceLevelsChanged, AuditSubjectTypes.ExternalProvider,
            id.ToString(), new { provider.ProviderId, Level = level.ToString(), Ebook = ebook?.ToString(), Audiobook = audiobook?.ToString() }, cancellationToken);
        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> SetDetailsAsync(
        Guid id, string displayName, string baseUrl, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return ExternalProviderCommandResult.Invalid("Enter a valid http(s) base URL.");
        }

        provider.SetDetails(displayName, baseUrl, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderUpdated, AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> SetApiKeyAsync(
        Guid id, string apiKey, CancellationToken cancellationToken)
    {
        var trimmed = apiKey?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ExternalProviderCommandResult.Invalid("An API key is required.");
        }

        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        provider.SetApiKey(
            protector.Protect(ExternalProviderSecretPurposes.ApiKey, trimmed),
            protector.FormatVersion,
            trimmed.Length <= 4 ? null : trimmed[^4..],
            currentUser.UserId,
            clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderApiKeySet, AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> ClearApiKeyAsync(Guid id, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        provider.ClearApiKey(currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderApiKeyCleared, AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> TestConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        var apiKey = provider.HasApiKey
            ? protector.Unprotect(ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
            : null;

        try
        {
            var manifest = await client.GetManifestAsync(provider.BaseUrl, apiKey, cancellationToken);
            var negotiatedVersion = ProtocolVersionNegotiation.Negotiate(manifest.ProtocolVersions);

            if (negotiatedVersion is null)
            {
                // No mutually supported protocol version — refuse to guess
                // (protocol v2 §0). The manifest was still reachable, so
                // record that much, but never proceed as if a version had
                // been agreed on.
                provider.RecordTestResult(
                    false,
                    $"{manifest.Name} declares protocol version(s) [{string.Join(", ", manifest.ProtocolVersions)}], " +
                        "none of which Family Librarian supports.",
                    protocolVersion: null,
                    capabilities: SerializeCapabilities(manifest.Capabilities),
                    currentUser.UserId,
                    clock.UtcNow,
                    manifest.InstanceId,
                    healthStatus: null,
                    searchOperationStatus: null,
                    acquireOperationStatus: null,
                    manifest.ManagementUrl,
                    manifest.DocumentationUrl);
                await store.SaveChangesAsync(cancellationToken);
                await audit.WriteAsync(
                    AuditActions.ExternalProviderTested, AuditSubjectTypes.ExternalProvider, id.ToString(),
                    new { provider.ProviderId, provider.LastTestSucceeded }, cancellationToken);
                return ExternalProviderCommandResult.Success(ToStatus(provider));
            }

            var health = await client.GetHealthAsync(provider.BaseUrl, apiKey, cancellationToken);
            provider.RecordTestResult(
                health.IsFullyOperational,
                health.IsFullyOperational
                    ? $"Reached {manifest.Name} (protocol v{negotiatedVersion})."
                    : (health.IsHealthy
                        ? $"The manifest was reachable, but {manifest.Name} reported its search or acquire " +
                            "capability as unavailable — see the health/search/acquire chips below."
                        : "The manifest was reachable, but the health check did not report healthy.")
                        + ProviderHealthIssueText.AsSuffix(health.ReportedIssues),
                negotiatedVersion,
                SerializeCapabilities(manifest.Capabilities),
                currentUser.UserId,
                clock.UtcNow,
                manifest.InstanceId,
                health.Status.ToString(),
                health.Search.ToString(),
                health.Acquire.ToString(),
                manifest.ManagementUrl,
                manifest.DocumentationUrl,
                manifestReached: true,
                healthIssues: health.ReportedIssues,
                providerVersion: manifest.Version);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            provider.RecordTestResult(
                false, $"The provider is unreachable: {exception.Message}", provider.CachedProtocolVersion,
                provider.CachedCapabilities, currentUser.UserId, clock.UtcNow);
        }

        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderTested, AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId, provider.LastTestSucceeded }, cancellationToken);

        return ExternalProviderCommandResult.Success(ToStatus(provider));
    }

    public async Task<ExternalProviderCommandResult> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        var provider = await store.FindAsync(id, cancellationToken);
        if (provider is null)
        {
            return ExternalProviderCommandResult.Invalid("That provider no longer exists.");
        }

        store.Remove(provider);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ExternalProviderRemoved, AuditSubjectTypes.ExternalProvider, id.ToString(),
            new { provider.ProviderId }, cancellationToken);

        return ExternalProviderCommandResult.Success(status: null);
    }

    /// <summary>
    /// A stable, human-legible flattening of the structured v2 capabilities
    /// object for the existing <c>Cached*</c>-string storage slot — e.g.
    /// <c>"mediaTypes:ebook;operations:search,acquire;features:pagination"</c>.
    /// Not machine-parsed anywhere else today; just what "Test Connection"
    /// displays.
    /// </summary>
    private static string SerializeCapabilities(ProviderCapabilities capabilities)
    {
        var parts = new List<string>();
        if (capabilities.MediaTypes.Count > 0)
        {
            parts.Add($"mediaTypes:{string.Join(',', capabilities.MediaTypes)}");
        }

        if (capabilities.Operations.Count > 0)
        {
            parts.Add($"operations:{string.Join(',', capabilities.Operations)}");
        }

        if (capabilities.Features.Count > 0)
        {
            parts.Add($"features:{string.Join(',', capabilities.Features)}");
        }

        return string.Join(';', parts);
    }

    private static ExternalProviderStatus ToStatus(ExternalProvider provider) => new(
        provider.Id,
        provider.ProviderId,
        provider.DisplayName,
        provider.BaseUrl,
        provider.IsEnabled,
        provider.RecheckSchedule.ToString(),
        provider.AutomaticAttemptLimit,
        provider.HasApiKey,
        provider.ApiKeyHint,
        provider.ApiKeySetAtUtc,
        provider.CachedProtocolVersion,
        provider.CachedProviderVersion,
        provider.CachedCapabilities,
        provider.CachedInstanceId,
        provider.InstanceReplacedSincePreviousTest,
        provider.CachedHealthStatus,
        provider.CachedSearchOperationStatus,
        provider.CachedAcquireOperationStatus,
        provider.CachedManagementUrl,
        provider.CachedDocumentationUrl,
        provider.LastTestedAtUtc,
        provider.LastTestSucceeded,
        provider.LastTestMessage,
        provider.CachedHealthIssues,
        provider.ConfidenceLevel.ToString(), provider.EbookConfidenceLevel?.ToString(),
        provider.AudiobookConfidenceLevel?.ToString(), provider.ConfidenceReviewedAtUtc is not null,
        Acquisition.ProviderInteractionFeatures.SupportsFallbackSearch(provider),
        provider.FallbackSearchEnabled, provider.InconclusiveSourceGraceMinutes,
        provider.HistoryDoubtedAtUtc, provider.HistoryDoubtNote);
}

public sealed record ExternalProviderStatus(
    Guid Id,
    string ProviderId,
    string DisplayName,
    string BaseUrl,
    bool IsEnabled,
    string RecheckSchedule,
    int AutomaticAttemptLimit,
    bool HasApiKey,
    string? ApiKeyHint,
    DateTimeOffset? ApiKeySetAtUtc,
    string? CachedProtocolVersion,
    string? CachedProviderVersion,
    string? CachedCapabilities,
    string? CachedInstanceId,
    bool InstanceReplacedSincePreviousTest,
    string? CachedHealthStatus,
    string? CachedSearchOperationStatus,
    string? CachedAcquireOperationStatus,
    string? CachedManagementUrl,
    string? CachedDocumentationUrl,
    DateTimeOffset? LastTestedAtUtc,
    bool? LastTestSucceeded,
    string? LastTestMessage,
    IReadOnlyList<ProviderHealthIssue> CachedHealthIssues,
    string ConfidenceLevel,
    string? EbookConfidenceLevel,
    string? AudiobookConfidenceLevel,
    bool ConfidenceReviewed,
    bool SupportsFallbackSearch,
    bool FallbackSearchEnabled,
    int InconclusiveSourceGraceMinutes,
    DateTimeOffset? HistoryDoubtedAtUtc = null,
    string? HistoryDoubtNote = null);

public sealed record ExternalProviderCommandResult(
    ExternalProviderCommandOutcome Outcome, ExternalProviderStatus? Status, string? Error)
{
    public static ExternalProviderCommandResult Success(ExternalProviderStatus? status) =>
        new(ExternalProviderCommandOutcome.Success, status, null);

    public static ExternalProviderCommandResult Invalid(string error) =>
        new(ExternalProviderCommandOutcome.Invalid, null, error);
}

public enum ExternalProviderCommandOutcome
{
    Success,
    Invalid
}
