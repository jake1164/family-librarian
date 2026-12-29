using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Application.Providers;

public interface IExternalProviderStore
{
    /// <summary>Every source on record, archived ones included, so history can name them.</summary>
    Task<IReadOnlyList<ExternalProvider>> ListAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ExternalProvider>> ListEnabledAsync(CancellationToken cancellationToken);

    /// <summary>Reads current provider settings without returning an earlier tracked entity.</summary>
    Task<IReadOnlyList<ExternalProvider>> ListEnabledSnapshotsAsync(CancellationToken cancellationToken) =>
        ListEnabledAsync(cancellationToken);

    Task<ExternalProvider?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Finds an archived source too: its id stays taken by its history.</summary>
    Task<ExternalProvider?> FindByProviderIdAsync(string providerId, CancellationToken cancellationToken);

    /// <summary>
    /// What on record points at the source: a download made through it, or an alert about it. Those rows are kept as
    /// history, so a source with any of them is archived rather than deleted.
    /// </summary>
    Task<ExternalProviderUsage> GetUsageAsync(Guid id, CancellationToken cancellationToken);

    void Add(ExternalProvider provider);

    void Remove(ExternalProvider provider);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>What still refers to a registered source, which decides what removing it means.</summary>
public enum ExternalProviderUsage
{
    /// <summary>Nothing. The source can be deleted.</summary>
    None,

    /// <summary>Only finished downloads or alerts. The source is archived so they keep their meaning.</summary>
    History,

    /// <summary>A download that is not finished here yet. It still needs the source, so the source stays.</summary>
    ActiveDownload
}
