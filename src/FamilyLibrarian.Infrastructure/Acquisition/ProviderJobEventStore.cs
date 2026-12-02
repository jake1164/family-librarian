using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Acquisition;

public sealed class ProviderJobEventStore(AppDbContext database) : IProviderJobEventStore
{
    public async Task<IReadOnlySet<string>> ListRecordedEventIdsAsync(
        Guid providerAcquisitionJobId, CancellationToken cancellationToken) =>
        (await database.ProviderJobEvents.AsNoTracking()
            .Where(record => record.ProviderAcquisitionJobId == providerAcquisitionJobId)
            .Select(record => record.ProviderEventId)
            .ToArrayAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ProviderJobEventRecord>> ListForRequestAsync(
        Guid requestId, CancellationToken cancellationToken) =>
        await database.ProviderJobEvents.AsNoTracking()
            .Where(record => record.RequestId == requestId)
            .OrderBy(record => record.OccurredAtUtc).ThenBy(record => record.RecordedAtUtc)
            .ToArrayAsync(cancellationToken);

    public void Add(ProviderJobEventRecord record) => database.ProviderJobEvents.Add(record);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
