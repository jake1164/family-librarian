using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Providers;

public sealed class ExternalProviderStore(AppDbContext database) : IExternalProviderStore
{
    public async Task<IReadOnlyList<ExternalProvider>> ListAsync(CancellationToken cancellationToken) =>
        await database.ExternalProviders.OrderBy(provider => provider.DisplayName).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<ExternalProvider>> ListEnabledAsync(CancellationToken cancellationToken) =>
        // A fixed order (oldest registered first), so the first source asked, and the one a tie goes to, never depends on
        // where the database happens to have stored a row that was edited since.
        await EnabledInSearchOrder().ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<ExternalProvider>> ListEnabledSnapshotsAsync(CancellationToken cancellationToken) =>
        await EnabledInSearchOrder().AsNoTracking().ToArrayAsync(cancellationToken);

    private IQueryable<ExternalProvider> EnabledInSearchOrder() =>
        database.ExternalProviders.Where(provider => provider.IsEnabled)
            .OrderBy(provider => provider.CreatedAtUtc).ThenBy(provider => provider.ProviderId);

    public Task<ExternalProvider?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        database.ExternalProviders.FirstOrDefaultAsync(provider => provider.Id == id, cancellationToken);

    public Task<ExternalProvider?> FindByProviderIdAsync(string providerId, CancellationToken cancellationToken)
    {
        var normalized = providerId.ToLowerInvariant();
        return database.ExternalProviders.FirstOrDefaultAsync(
            provider => provider.ProviderId == normalized, cancellationToken);
    }

    public async Task<ExternalProviderUsage> GetUsageAsync(Guid id, CancellationToken cancellationToken)
    {
        var jobs = database.ProviderAcquisitionJobs.Where(job => job.ExternalProviderId == id);
        // A job the source has finished is still due while its file has to be collected.
        if (await jobs.AnyAsync(
                job => job.NextPollAtUtc != null ||
                    job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                    job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running ||
                    job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting,
                cancellationToken))
        {
            return ExternalProviderUsage.ActiveDownload;
        }

        return await jobs.AnyAsync(cancellationToken) ||
            await database.ProviderInteractionAlerts.AnyAsync(alert => alert.ExternalProviderId == id, cancellationToken)
                ? ExternalProviderUsage.History
                : ExternalProviderUsage.None;
    }

    public void Add(ExternalProvider provider) => database.ExternalProviders.Add(provider);

    public void Remove(ExternalProvider provider) => database.ExternalProviders.Remove(provider);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
