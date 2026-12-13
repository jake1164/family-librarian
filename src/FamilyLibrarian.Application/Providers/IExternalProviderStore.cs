using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Application.Providers;

public interface IExternalProviderStore
{
    Task<IReadOnlyList<ExternalProvider>> ListAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ExternalProvider>> ListEnabledAsync(CancellationToken cancellationToken);

    /// <summary>Reads current provider settings without returning an earlier tracked entity.</summary>
    Task<IReadOnlyList<ExternalProvider>> ListEnabledSnapshotsAsync(CancellationToken cancellationToken) =>
        ListEnabledAsync(cancellationToken);

    Task<ExternalProvider?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<ExternalProvider?> FindByProviderIdAsync(string providerId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether anything on record points at the source: a download made through it, or an alert about it. Those rows
    /// are kept as history, so a source with any of them cannot be deleted; it can be switched off.
    /// </summary>
    Task<bool> HasActivityAsync(Guid id, CancellationToken cancellationToken);

    void Add(ExternalProvider provider);

    void Remove(ExternalProvider provider);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
