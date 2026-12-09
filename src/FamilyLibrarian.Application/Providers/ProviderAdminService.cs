using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Application.Providers;

/// <summary>
/// The administrative commands behind the built-in provider settings surfaces.
/// </summary>
/// <remarks>
/// Every method here is authorized as Admin at the endpoint boundary. This type
/// enforces the rules that must hold regardless of which caller reaches it: a
/// stored credential is never returned, an externally managed credential is never
/// overwritten, and each mutation writes a secret-free audit event.
/// </remarks>
public sealed class ProviderAdminService(
    IProviderRegistry registry,
    IProviderSettingsStore store,
    ICredentialProtector protector,
    IAuditWriter audit,
    ICurrentUser currentUser,
    IClock clock)
{
    public async Task<IReadOnlyList<ProviderStatus>> GetStatusesAsync(
        CancellationToken cancellationToken)
    {
        var settings = await store.GetAllAsync(cancellationToken);
        var byProviderId = settings.ToDictionary(
            setting => setting.ProviderId,
            StringComparer.OrdinalIgnoreCase);

        return registry.GetInstalledProviders()
            .Select(descriptor =>
            {
                byProviderId.TryGetValue(descriptor.Id, out var setting);
                return ToStatus(descriptor, setting);
            })
            .ToArray();
    }

    public async Task<ProviderStatus?> GetStatusAsync(
        string providerId,
        CancellationToken cancellationToken)
    {
        var descriptor = registry.Find(providerId);
        if (descriptor is null)
        {
            return null;
        }

        var setting = await store.FindAsync(descriptor.Id, cancellationToken);
        return ToStatus(descriptor, setting);
    }

    public async Task<ProviderCommandResult> SetEnabledAsync(
        string providerId,
        bool isEnabled,
        CancellationToken cancellationToken)
    {
        var descriptor = registry.Find(providerId);
        if (descriptor is null)
        {
            return ProviderCommandResult.NotFound();
        }

        var setting = await store.GetOrCreateAsync(descriptor.Id, cancellationToken);

        // Refuse to enable a credentialed provider that has no usable credential.
        // Allowing it would produce a provider that looks on but silently fails
        // every search, which is worse than a clear rejection.
        if (isEnabled &&
            descriptor.RequiresCredential &&
            !descriptor.HasExternallyManagedCredential &&
            !setting.HasStoredCredential)
        {
            return ProviderCommandResult.Invalid(
                $"{descriptor.DisplayName} needs an API key before it can be enabled.");
        }

        setting.SetEnabled(isEnabled, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            isEnabled ? AuditActions.ProviderEnabled : AuditActions.ProviderDisabled,
            AuditSubjectTypes.Provider,
            descriptor.Id,
            new { descriptor.Id, Enabled = isEnabled },
            cancellationToken);

        return ProviderCommandResult.Success(ToStatus(descriptor, setting));
    }

    public async Task<ProviderCommandResult> SetCredentialAsync(
        string providerId,
        string credential,
        CancellationToken cancellationToken)
    {
        var descriptor = registry.Find(providerId);
        if (descriptor is null)
        {
            return ProviderCommandResult.NotFound();
        }

        if (!descriptor.RequiresCredential)
        {
            return ProviderCommandResult.Invalid(
                $"{descriptor.DisplayName} does not use an API key.");
        }

        if (descriptor.HasExternallyManagedCredential)
        {
            return ProviderCommandResult.Invalid(
                $"{descriptor.DisplayName} is configured by this deployment. Change it where the deployment secret is managed.");
        }

        var trimmed = credential?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ProviderCommandResult.Invalid("An API key is required.");
        }

        if (trimmed.Length > 512)
        {
            return ProviderCommandResult.Invalid("That API key is longer than this field allows.");
        }

        var setting = await GetOrCreateSettingAsync(descriptor, cancellationToken);
        var wasEnabledBeforeSave = setting.IsEnabled;
        setting.SetCredential(
            protector.Protect(descriptor.Id, trimmed),
            protector.FormatVersion,
            BuildHint(trimmed),
            currentUser.UserId,
            clock.UtcNow);

        // Saving a working key is the admin's clear signal they want this
        // provider active -- and the setup card's own text already promises
        // exactly this ("Save a working API key above to enable this
        // provider"), but nothing ever actually did it. The enable switch's
        // first click on an unconfigured provider only ever reveals this
        // form (see Integrations.razor's SetEnabledAsync remarks) rather
        // than calling this endpoint, so an admin who stops after Save +
        // Test — reasonably, since the card now visibly shows a successful
        // test — was left with a saved-and-verified-but-silently-disabled
        // provider with no further prompt telling them a second click was
        // still required.
        if (!wasEnabledBeforeSave)
        {
            setting.SetEnabled(true, currentUser.UserId, clock.UtcNow);
        }

        await store.SaveChangesAsync(cancellationToken);

        // The audit detail records that a key was set, never the key itself.
        await audit.WriteAsync(
            AuditActions.ProviderCredentialSet,
            AuditSubjectTypes.Provider,
            descriptor.Id,
            new { descriptor.Id, HasCredential = true },
            cancellationToken);

        if (!wasEnabledBeforeSave)
        {
            await audit.WriteAsync(
                AuditActions.ProviderEnabled,
                AuditSubjectTypes.Provider,
                descriptor.Id,
                new { descriptor.Id, Enabled = true },
                cancellationToken);
        }

        return ProviderCommandResult.Success(ToStatus(descriptor, setting));
    }

    public async Task<ProviderCommandResult> ClearCredentialAsync(
        string providerId,
        CancellationToken cancellationToken)
    {
        var descriptor = registry.Find(providerId);
        if (descriptor is null)
        {
            return ProviderCommandResult.NotFound();
        }

        if (descriptor.HasExternallyManagedCredential)
        {
            return ProviderCommandResult.Invalid(
                $"{descriptor.DisplayName} is configured by this deployment. Change it where the deployment secret is managed.");
        }

        var setting = await GetOrCreateSettingAsync(descriptor, cancellationToken);
        setting.ClearCredential(currentUser.UserId, clock.UtcNow);

        // Clearing the key strands a credentialed provider, so switch it off in
        // the same transaction rather than leaving it enabled-but-broken.
        if (descriptor.RequiresCredential && setting.IsEnabled)
        {
            setting.SetEnabled(false, currentUser.UserId, clock.UtcNow);
        }

        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ProviderCredentialCleared,
            AuditSubjectTypes.Provider,
            descriptor.Id,
            new { descriptor.Id, HasCredential = false },
            cancellationToken);

        return ProviderCommandResult.Success(ToStatus(descriptor, setting));
    }

    /// <summary>
    /// Records the outcome of a server-side connection test. The caller performs
    /// the probe; this persists and audits the result.
    /// </summary>
    public async Task<ProviderCommandResult> RecordTestResultAsync(
        string providerId,
        bool succeeded,
        string? message,
        CancellationToken cancellationToken)
    {
        var descriptor = registry.Find(providerId);
        if (descriptor is null)
        {
            return ProviderCommandResult.NotFound();
        }

        var setting = await GetOrCreateSettingAsync(descriptor, cancellationToken);
        setting.RecordTestResult(succeeded, message, currentUser.UserId, clock.UtcNow);
        await store.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(
            AuditActions.ProviderTested,
            AuditSubjectTypes.Provider,
            descriptor.Id,
            new { descriptor.Id, Succeeded = succeeded },
            cancellationToken);

        return ProviderCommandResult.Success(ToStatus(descriptor, setting));
    }

    // A stored setting wins over the deployment default, so a new one starts where the provider already stands.
    // Otherwise recording a test result would switch an on-by-default provider off.
    private async Task<ProviderSetting> GetOrCreateSettingAsync(
        ProviderDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var isNew = await store.FindAsync(descriptor.Id, cancellationToken) is null;
        var setting = await store.GetOrCreateAsync(descriptor.Id, cancellationToken);
        if (isNew)
        {
            setting.SetEnabled(descriptor.DefaultEnabled, currentUser.UserId, clock.UtcNow);
        }

        return setting;
    }

    private static ProviderStatus ToStatus(
        ProviderDescriptor descriptor,
        ProviderSetting? setting) => new(
            descriptor.Id,
            descriptor.DisplayName,
            descriptor.Capabilities,
            descriptor.RequiresCredential,
            // Shared with the search path so this page cannot claim a provider is
            // on while search skips it.
            ProviderState.IsEnabled(descriptor, setting),
            // Deliberately not ProviderState.HasCredential: that returns
            // true for keyless providers, which would show "key stored" against
            // Open Library. This is strictly "a secret exists for this provider".
            descriptor.HasExternallyManagedCredential || (setting?.HasStoredCredential ?? false),
            descriptor.HasExternallyManagedCredential,
            descriptor.HasExternallyManagedCredential ? null : setting?.CredentialHint,
            descriptor.HasExternallyManagedCredential ? null : setting?.CredentialSetAtUtc,
            setting?.LastTestedAtUtc,
            setting?.LastTestSucceeded,
            setting?.LastTestMessage,
            descriptor.SetupInstructions,
            descriptor.SetupLinks ?? []);

    private static string? BuildHint(string credential) =>
        credential.Length <= 4 ? null : credential[^4..];
}

public sealed record ProviderCommandResult(
    ProviderCommandOutcome Outcome,
    ProviderStatus? Status,
    string? Error)
{
    public static ProviderCommandResult Success(ProviderStatus status) =>
        new(ProviderCommandOutcome.Success, status, null);

    public static ProviderCommandResult NotFound() =>
        new(ProviderCommandOutcome.NotFound, null, null);

    public static ProviderCommandResult Invalid(string error) =>
        new(ProviderCommandOutcome.Invalid, null, error);
}

public enum ProviderCommandOutcome
{
    Success,
    NotFound,
    Invalid
}
