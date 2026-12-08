using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Persistence;

public sealed class ProviderAttemptRepository(AppDbContext database) : IProviderAttemptRepository
{
    public async Task<IReadOnlyList<ProviderAttempt>> ListForRequestAsync(
        Guid requestId,
        CancellationToken cancellationToken) =>
        await database.ProviderAttempts
            .Where(attempt => attempt.RequestId == requestId)
            .OrderByDescending(attempt => attempt.AttemptedAtUtc)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderAttempt>> ListLedgerForHistoryAsync(
        Guid requestId,
        CancellationToken cancellationToken) =>
        await database.ProviderAttempts
            .AsNoTracking()
            .Where(attempt => attempt.RequestId == requestId)
            .ToArrayAsync(cancellationToken);

    public async Task<ProviderAttemptRunPage?> ListRunPageAsync(
        Guid requestId, Guid firstEntryId, Guid lastEntryId, int page, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);

        var ends = await database.ProviderAttempts
            .AsNoTracking()
            .Where(attempt => attempt.RequestId == requestId && (attempt.Id == firstEntryId || attempt.Id == lastEntryId))
            .ToArrayAsync(cancellationToken);
        var first = ends.SingleOrDefault(attempt => attempt.Id == firstEntryId);
        var last = ends.SingleOrDefault(attempt => attempt.Id == lastEntryId);
        if (first is null || last is null ||
            first.RequestFormatId != last.RequestFormatId || first.ProviderId != last.ProviderId ||
            ProviderAttemptOrder.Compare(first, last) > 0)
        {
            return null;
        }

        // The run is every row of this request, format and source from the first through the last in (time, id) order. The
        // time bounds use the (format, source, time) index; the id comparisons only matter for rows at the two end instants.
        var firstAt = first.AttemptedAtUtc;
        var lastAt = last.AttemptedAtUtc;
        var run = database.ProviderAttempts
            .AsNoTracking()
            .Where(attempt => attempt.RequestId == requestId &&
                attempt.RequestFormatId == first.RequestFormatId && attempt.ProviderId == first.ProviderId &&
                attempt.AttemptedAtUtc >= firstAt && attempt.AttemptedAtUtc <= lastAt &&
                (attempt.AttemptedAtUtc > firstAt || attempt.Id.CompareTo(firstEntryId) >= 0) &&
                (attempt.AttemptedAtUtc < lastAt || attempt.Id.CompareTo(lastEntryId) <= 0));

        var total = await run.CountAsync(cancellationToken);
        var effectivePage = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var rows = await run
            .OrderByDescending(attempt => attempt.AttemptedAtUtc)
            .ThenByDescending(attempt => attempt.Id)
            .Skip((effectivePage - 1) * pageSize)
            .Take(pageSize)
            .ToArrayAsync(cancellationToken);
        return new ProviderAttemptRunPage(rows, total, effectivePage);
    }

    public async Task<IReadOnlyList<ProviderAttempt>> ListRecentAsync(
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCount);

        // The dashboard shows one row per format+provider lookup, not every
        // outcome in that lookup's history. Over-fetch a wider recent window
        // so collapsing repeated lookups for the same format+provider still
        // leaves a full page of distinct rows, then trim to the requested
        // count. Grouping happens in memory because EF Core cannot translate
        // a "latest per group" query against Npgsql.
        var recent = await database.ProviderAttempts
            .AsNoTracking()
            .OrderByDescending(attempt => attempt.AttemptedAtUtc)
            .ThenByDescending(attempt => attempt.Id)
            .Take(maximumCount * 3)
            .ToArrayAsync(cancellationToken);

        return recent
            .GroupBy(attempt => (attempt.RequestFormatId, attempt.ProviderId))
            .Select(group => group.First())
            .Take(maximumCount)
            .ToArray();
    }

    public async Task<IReadOnlyList<SearchVariantAttempt>> ListVariantAttemptsAsync(
        Guid requestFormatId, string providerId, CancellationToken cancellationToken)
    {
        var normalizedProviderId = providerId.Trim().ToLowerInvariant();
        return await database.SearchVariantAttempts
            .Where(row => row.RequestFormatId == requestFormatId && row.ProviderId == normalizedProviderId)
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchVariantAttempt>> ListVariantAttemptsForRequestAsync(
        Guid requestId, CancellationToken cancellationToken) =>
        await database.SearchVariantAttempts
            .AsNoTracking()
            .Where(row => database.RequestFormats.Any(format => format.Id == row.RequestFormatId && format.RequestId == requestId))
            .ToArrayAsync(cancellationToken);

    public void AddVariantAttempt(SearchVariantAttempt attempt) => database.SearchVariantAttempts.Add(attempt);

    public Task<ProviderAttempt?> FindLatestForFormatAsync(
        Guid requestFormatId,
        string providerId,
        CancellationToken cancellationToken)
    {
        // Provider ids are normalized at the domain boundary. Normalize the
        // parameter before composing SQL so PostgreSQL can use the composite
        // index instead of applying a function to its provider_id column.
        var normalizedProviderId = providerId.Trim().ToLowerInvariant();
        return database.ProviderAttempts
            .Where(attempt => attempt.RequestFormatId == requestFormatId && attempt.ProviderId == normalizedProviderId)
            .OrderByDescending(attempt => attempt.AttemptedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProviderAttempt>> ListLatestByProviderAsync(
        CancellationToken cancellationToken) =>
        await database.ProviderAttempts
            .AsNoTracking()
            .GroupBy(attempt => attempt.ProviderId)
            .Select(group => group
                .OrderByDescending(attempt => attempt.AttemptedAtUtc)
                .ThenByDescending(attempt => attempt.Id)
                .First())
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderAttempt>> ListRecentForHealthAsync(
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCount);

        return await database.ProviderAttempts
            .AsNoTracking()
            .OrderByDescending(attempt => attempt.AttemptedAtUtc)
            .ThenByDescending(attempt => attempt.Id)
            .Take(maximumCount)
            .ToArrayAsync(cancellationToken);
    }

    public void Add(ProviderAttempt attempt) => database.ProviderAttempts.Add(attempt);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
