using System.Security.Cryptography;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Application.Providers;

/// <summary>
/// An administrator's view of a provider's account information (docs/04 §8d). Reading it changes nothing and no rule
/// anywhere depends on it: approval choices, confirmations and holds come from the provider's job status alone.
/// </summary>
public sealed class ProviderAccountService(
    IExternalProviderStore providers,
    IExternalProviderClient client,
    ICredentialProtector protector,
    IProviderAcquisitionJobStore jobs,
    ProviderAccountCache cache,
    IClock clock)
{
    /// <summary>Null when there is no such provider.</summary>
    public async Task<ProviderAccountsView?> GetAsync(Guid externalProviderId, CancellationToken cancellationToken)
    {
        var provider = await providers.FindAsync(externalProviderId, cancellationToken);
        return provider is null ? null : await ReadAsync(provider, cancellationToken);
    }

    /// <summary>
    /// The account a job belongs to: the one row of its own provider's answer carrying the id the job's latest status
    /// named, compared exactly. A source's name or summary never decides this. Null when there is no such job.
    /// </summary>
    public async Task<ProviderCopyAccount?> GetForJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await jobs.FindAsync(jobId, cancellationToken);
        if (job is null)
        {
            return null;
        }

        if (job.ProviderAccountId is not { } accountId ||
            await providers.FindAsync(job.ExternalProviderId, cancellationToken) is not { } provider ||
            !Reports(provider))
        {
            return new(ProviderCopyAccountState.None);
        }

        // An id means something only to the instance that issued it.
        if (job.ProviderInstanceId is null ||
            !string.Equals(job.ProviderInstanceId, provider.CachedInstanceId, StringComparison.Ordinal))
        {
            return new(ProviderCopyAccountState.Unmatched);
        }

        var view = await ReadAsync(provider, cancellationToken);
        if (view.List is not { } list)
        {
            return new(ProviderCopyAccountState.Unavailable);
        }

        // A shortened list is fine so long as it holds this row.
        var rows = list.Accounts.Where(account => string.Equals(account.AccountId, accountId, StringComparison.Ordinal))
            .ToArray();
        return rows.Length == 1 && list.RepeatedIds?.Contains(accountId, StringComparer.Ordinal) != true
            ? new(ProviderCopyAccountState.Matched, rows[0])
            : new(ProviderCopyAccountState.Unmatched);
    }

    private static bool Reports(ExternalProvider provider) =>
        provider.IsEnabled && ProviderInteractionFeatures.SupportsAccountReadiness(provider);

    private async Task<ProviderAccountsView> ReadAsync(ExternalProvider provider, CancellationToken cancellationToken)
    {
        if (!Reports(provider))
        {
            return new(ProviderAccountsState.NotSupported);
        }

        var connection = $"{provider.BaseUrl}\n{provider.ApiKeySetAtUtc:O}\n{provider.CachedInstanceId}";
        var list = await cache.GetAsync(
            provider.Id, connection, () => clock.UtcNow,
            async () =>
            {
                try
                {
                    var apiKey = provider.HasApiKey
                        ? protector.Unprotect(
                            ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
                        : null;
                    return await client.GetAccountsAsync(provider.BaseUrl, apiKey, cancellationToken);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                    exception is HttpRequestException or TaskCanceledException or TimeoutException
                        or ExternalProviderProtocolException or CryptographicException)
                {
                    return null;
                }
            },
            cancellationToken);
        return list is null ? new(ProviderAccountsState.Unavailable) : new(ProviderAccountsState.Available, list);
    }
}

public enum ProviderAccountsState
{
    NotSupported,
    Unavailable,
    Available
}

public sealed record ProviderAccountsView(ProviderAccountsState State, ProviderAccountList? List = null);

public enum ProviderCopyAccountState
{
    None,
    Unavailable,
    Unmatched,
    Matched
}

public sealed record ProviderCopyAccount(ProviderCopyAccountState State, ProviderAccount? Account = null);
