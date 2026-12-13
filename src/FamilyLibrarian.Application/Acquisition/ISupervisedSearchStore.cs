using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

public interface ISupervisedSearchStore
{
    Task<SupervisedSearch?> FindAsync(
        Guid requestFormatId, Guid externalProviderId, DateTimeOffset cycleStartedAtUtc,
        CancellationToken cancellationToken);

    /// <summary>Re-reads a tracked record after waiting for another search of the same format to finish.</summary>
    Task ReloadAsync(SupervisedSearch search, CancellationToken cancellationToken);

    Task<IReadOnlyList<SupervisedSearch>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>Every source's record for one format in one request cycle, as read-only snapshots.</summary>
    Task<IReadOnlyList<SupervisedSearch>> ListForFormatAsync(
        Guid requestFormatId, DateTimeOffset cycleStartedAtUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Eligible pending searches of fulfilled formats and eligible failed searches due for another try, oldest first.
    /// </summary>
    Task<IReadOnlyList<SupervisedSearch>> ListDeferredSearchesDueAsync(
        IReadOnlyCollection<Guid> providerIds, DateTimeOffset atUtc, int limit, CancellationToken cancellationToken);

    void Add(SupervisedSearch search);

    Task EnqueueIfMissingAsync(SupervisedSearch search, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
