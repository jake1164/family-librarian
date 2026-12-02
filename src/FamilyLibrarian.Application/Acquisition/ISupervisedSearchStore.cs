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

    void Add(SupervisedSearch search);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
