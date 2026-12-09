using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Delivery;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Publishing;

/// <summary>
/// The publishing history's count and page, computed by PostgreSQL: the resolved CWA imports, Audiobookshelf deliveries and
/// Kindle sends are joined to their titles, filtered, combined with <c>UNION ALL</c>, ordered newest first and cut to one page
/// with <c>OFFSET</c>/<c>LIMIT</c>. Only ids and times leave the database here; the page's records are then fetched by id.
/// </summary>
/// <remarks>
/// The order is the finish time (creation time while nothing finished) and then the id and destination, so it is fully unique:
/// two records finished in the same instant never swap places between pages. Unresolved records (failed, held, waiting) are not
/// in this query at all; they are current work, which this feature neither pages nor filters. Each branch joins the same
/// tables as its repository's projection, so the count matches what the page can show.
/// </remarks>
public sealed class PublishingHistoryIndex(AppDbContext database) : IPublishingHistoryIndex
{
    public async Task<int> CountAsync(PublishingHistoryFilter filter, CancellationToken cancellationToken)
    {
        var query = Build(filter);
        return query is null ? 0 : await query.CountAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PublishingHistoryKey>> PageAsync(
        PublishingHistoryFilter filter, int skip, int take, CancellationToken cancellationToken)
    {
        var query = Build(filter);
        if (query is null)
        {
            return [];
        }

        var rows = await query
            .OrderByDescending(row => row.AtUtc)
            .ThenByDescending(row => row.Id)
            .ThenBy(row => row.Destination)
            .Skip(skip)
            .Take(take)
            .ToArrayAsync(cancellationToken);
        return [.. rows.Select(row => new PublishingHistoryKey(row.Destination, row.Id, row.AtUtc))];
    }

    private IQueryable<HistoryRow>? Build(PublishingHistoryFilter filter)
    {
        var title = NormalizedTitle(filter.Title);
        var pattern = title is null ? null : $"%{Escape(title)}%";
        IQueryable<HistoryRow>? combined = null;

        // A branch is left out when the destination or status filter cannot match it, so it costs nothing.
        if (Wants(filter, PublishingDestination.Cwa, PublishingHistoryStatuses.Available))
        {
            combined = Add(combined, CwaRows(pattern));
        }

        if (Wants(filter, PublishingDestination.Audiobookshelf, PublishingHistoryStatuses.Delivered))
        {
            combined = Add(combined, AudiobookshelfRows(pattern));
        }

        if (WantsKindle(filter))
        {
            combined = Add(combined, KindleRows(filter.Status, pattern));
        }

        return combined;
    }

    private static IQueryable<HistoryRow> Add(IQueryable<HistoryRow>? combined, IQueryable<HistoryRow> next) =>
        combined is null ? next : combined.Concat(next);

    private static bool Wants(PublishingHistoryFilter filter, PublishingDestination destination, string status) =>
        (filter.Destination is null || filter.Destination == destination) &&
        (filter.Status is null || filter.Status == status);

    private static bool WantsKindle(PublishingHistoryFilter filter) =>
        (filter.Destination is null || filter.Destination == PublishingDestination.Kindle) &&
        (filter.Status is null || PublishingHistoryStatuses.DestinationOf(filter.Status) == PublishingDestination.Kindle);

    private IQueryable<HistoryRow> CwaRows(string? pattern) =>
        from import in database.LibraryImports
        where import.Status == LibraryImportStatus.Available
        join asset in database.MediaAssets on import.AssetId equals asset.Id
        join format in database.RequestFormats on asset.AssociatedRequestFormatId equals format.Id
        join work in database.Works on asset.WorkId equals work.Id
        where pattern == null || EF.Functions.ILike(work.CanonicalTitle, pattern, "\\")
        select new HistoryRow
        {
            Destination = PublishingDestination.Cwa,
            Id = import.Id,
            AtUtc = import.CompletedAtUtc ?? import.CreatedAtUtc
        };

    private IQueryable<HistoryRow> AudiobookshelfRows(string? pattern) =>
        from delivery in database.Deliveries
        where delivery.Status == AudiobookshelfDeliveryStatus.Delivered
        let representativeAssetId = delivery.AssetId ?? database.MediaAssets
            .Where(asset => asset.BundleId == delivery.BundleId && asset.BundleSequence == 1)
            .Select(asset => asset.Id)
            .FirstOrDefault()
        join asset in database.MediaAssets on representativeAssetId equals asset.Id
        join format in database.RequestFormats on asset.AssociatedRequestFormatId equals format.Id
        join work in database.Works on asset.WorkId equals work.Id
        where pattern == null || EF.Functions.ILike(work.CanonicalTitle, pattern, "\\")
        select new HistoryRow
        {
            Destination = PublishingDestination.Audiobookshelf,
            Id = delivery.Id,
            AtUtc = delivery.CompletedAtUtc ?? delivery.CreatedAtUtc
        };

    /// <summary>The latest attempt of each Kindle delivery that is resolved (or the one status asked for).</summary>
    private IQueryable<HistoryRow> KindleRows(string? status, string? pattern)
    {
        var attempts = database.DeliveryAttempts
            .Where(attempt => !database.DeliveryAttempts.Any(later => later.DeliveryId == attempt.DeliveryId &&
                later.AttemptNumber > attempt.AttemptNumber))
            .Where(KindleResolution.IsResolved(database.DeliveryTargets));
        attempts = status switch
        {
            PublishingHistoryStatuses.Received => attempts.Where(attempt =>
                attempt.Status == DeliveryAttemptStatus.Submitted && attempt.ConfirmationStatus == DeliveryConfirmationStatus.Confirmed),
            PublishingHistoryStatuses.SentUnconfirmed => attempts.Where(attempt =>
                attempt.Status == DeliveryAttemptStatus.Submitted && attempt.ConfirmationStatus == DeliveryConfirmationStatus.Unconfirmed),
            PublishingHistoryStatuses.Cancelled => attempts.Where(attempt => attempt.Status == DeliveryAttemptStatus.Cancelled),
            _ => attempts
        };

        return from attempt in attempts
               join request in database.BookRequests on attempt.RequestId equals request.Id into requestJoin
               from request in requestJoin.DefaultIfEmpty()
               join work in database.Works on request.WorkId equals work.Id into workJoin
               from work in workJoin.DefaultIfEmpty()
               where pattern == null || EF.Functions.ILike(attempt.BookTitle ?? work.CanonicalTitle, pattern, "\\")
               select new HistoryRow
               {
                   Destination = PublishingDestination.Kindle,
                   Id = attempt.Id,
                   AtUtc = attempt.CompletedAtUtc ?? attempt.CreatedAtUtc
               };
    }

    private static string? NormalizedTitle(string? title)
    {
        var trimmed = title?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>A typed title is text, never a pattern: <c>%</c>, <c>_</c> and the escape character match themselves.</summary>
    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private sealed class HistoryRow
    {
        public PublishingDestination Destination { get; set; }

        public Guid Id { get; set; }

        public DateTimeOffset AtUtc { get; set; }
    }
}
