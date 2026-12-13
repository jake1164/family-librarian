using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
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

    public async Task<IReadOnlyList<SupervisedSearch>> ListForFormatAsync(
        Guid requestFormatId, DateTimeOffset cycleStartedAtUtc, CancellationToken cancellationToken) =>
        await database.SupervisedSearches.AsNoTracking()
            .Where(search => search.RequestFormatId == requestFormatId && search.CycleStartedAtUtc == cycleStartedAtUtc)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<SupervisedSearch>> ListDeferredSearchesDueAsync(
        IReadOnlyCollection<Guid> providerIds, DateTimeOffset atUtc, int limit, CancellationToken cancellationToken) =>
        await database.SupervisedSearches.AsNoTracking()
            .Where(search => providerIds.Contains(search.ExternalProviderId) &&
                database.BookRequests.Any(request => request.Id == search.RequestId &&
                    request.Status != RequestStatus.Cancelled && request.Status != RequestStatus.NotAvailable &&
                    !request.StatusHistory.Any(history => history.ToStatus == RequestStatus.PendingAcquisition &&
                        history.FromStatus != RequestStatus.NeedsReview && history.FromStatus != RequestStatus.PendingAcquisition &&
                        history.OccurredAtUtc > search.CycleStartedAtUtc)) &&
                database.RequestFormats.Any(format => format.Id == search.RequestFormatId &&
                    format.Status != RequestFormatStatus.Cancelled && format.Status != RequestFormatStatus.NotAvailable) &&
                (search.CompletedAtUtc == null && search.NextAttemptAtUtc != null && search.NextAttemptAtUtc <= atUtc ||
                    (search.CompletedAtUtc == null && search.FailedAttempts == 0 ||
                        database.ExternalProviders.Any(provider => provider.Id == search.ExternalProviderId &&
                            provider.FallbackSearchEnabledAtUtc >
                                (search.SearchedSourceEnabledAtUtc ?? search.CompletedAtUtc ?? search.UpdatedAtUtc))) &&
                    (database.RequestFormats.Any(format => format.Id == search.RequestFormatId &&
                        format.Status == RequestFormatStatus.Available) ||
                     database.MediaAssets.Any(asset => asset.AssociatedRequestFormatId == search.RequestFormatId &&
                         asset.StorageState != MediaAssetStorageState.Unmatched && asset.StorageState != MediaAssetStorageState.Rejected &&
                         asset.StorageState != MediaAssetStorageState.Destroyed))))
            .OrderBy(search => search.NextAttemptAtUtc ?? search.UpdatedAtUtc)
            .ThenBy(search => search.Id)
            .Take(limit)
            .ToArrayAsync(cancellationToken);

    public void Add(SupervisedSearch search) => database.SupervisedSearches.Add(search);

    public Task EnqueueIfMissingAsync(SupervisedSearch search, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO acquisition.supervised_searches (
                id, request_id, request_format_id, external_provider_id, provider_id,
                cycle_started_at_utc, updated_at_utc, failed_attempts, candidate_count, candidates_json)
            VALUES ({search.Id}, {search.RequestId}, {search.RequestFormatId}, {search.ExternalProviderId},
                {search.ProviderId}, {search.CycleStartedAtUtc}, {search.UpdatedAtUtc}, 0, 0, '[]'::jsonb)
            ON CONFLICT (request_format_id, external_provider_id, cycle_started_at_utc) DO NOTHING
            """, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
