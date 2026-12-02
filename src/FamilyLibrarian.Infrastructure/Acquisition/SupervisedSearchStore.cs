using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Acquisition;

public sealed class SupervisedSearchStore(AppDbContext database) : ISupervisedSearchStore
{
    public Task<SupervisedSearch?> FindAsync(
        Guid requestFormatId, Guid externalProviderId, DateTimeOffset cycleStartedAtUtc,
        CancellationToken cancellationToken) =>
        database.SupervisedSearches.SingleOrDefaultAsync(
            search => search.RequestFormatId == requestFormatId &&
                search.ExternalProviderId == externalProviderId &&
                search.CycleStartedAtUtc == cycleStartedAtUtc,
            cancellationToken);

    public Task ReloadAsync(SupervisedSearch search, CancellationToken cancellationToken) =>
        database.Entry(search).ReloadAsync(cancellationToken);

    public async Task<IReadOnlyList<SupervisedSearch>> ListForRequestAsync(
        Guid requestId, CancellationToken cancellationToken) =>
        await database.SupervisedSearches.AsNoTracking()
            .Where(search => search.RequestId == requestId)
            .ToArrayAsync(cancellationToken);

    public void Add(SupervisedSearch search) => database.SupervisedSearches.Add(search);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
