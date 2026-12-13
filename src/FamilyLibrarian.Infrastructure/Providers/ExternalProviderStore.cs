using FamilyLibrarian.Application.Providers;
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

    public async Task<bool> HasActivityAsync(Guid id, CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs.AnyAsync(job => job.ExternalProviderId == id, cancellationToken) ||
        await database.ProviderInteractionAlerts.AnyAsync(alert => alert.ExternalProviderId == id, cancellationToken);

    public void Add(ExternalProvider provider) => database.ExternalProviders.Add(provider);

    public void Remove(ExternalProvider provider) => database.ExternalProviders.Remove(provider);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
