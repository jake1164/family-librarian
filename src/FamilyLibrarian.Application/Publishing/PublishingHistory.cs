using FamilyLibrarian.Application.Delivery;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>The three places an approved file can be published to. The names match the destination headings on the page.</summary>
public enum PublishingDestination
{
    Cwa = 1,
    Audiobookshelf = 2,
    Kindle = 3
}

/// <summary>
/// The status words a finished publishing record can have, in each destination's own terminology (CWA says Available,
/// Audiobookshelf says Delivered, Kindle says Received or Sent — receipt unconfirmed). Only resolved records reach the history;
/// anything unresolved (failed, held, waiting, unknown) is current work and never filtered or paged.
/// </summary>
public static class PublishingHistoryStatuses
{
    /// <summary>A CWA import that was found in the CWA library.</summary>
    public const string Available = "Available";

    /// <summary>An Audiobookshelf delivery that was found in the library.</summary>
    public const string Delivered = "Delivered";

    /// <summary>A Kindle send the recipient confirmed arrived.</summary>
    public const string Received = "Received";

    /// <summary>A Kindle send CWA accepted whose arrival nobody has confirmed (nor reported missing).</summary>
    public const string SentUnconfirmed = "SentUnconfirmed";

    /// <summary>A Kindle delivery that was cancelled.</summary>
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Available, Delivered, Received, SentUnconfirmed, Cancelled];

    public static bool IsKnown(string status) => All.Contains(status, StringComparer.Ordinal);

    /// <summary>The destination whose records carry a status; Cancelled and the Kindle statuses belong to Kindle alone.</summary>
    public static PublishingDestination DestinationOf(string status) => status switch
    {
        Available => PublishingDestination.Cwa,
        Delivered => PublishingDestination.Audiobookshelf,
        _ => PublishingDestination.Kindle
    };
}

/// <summary>Page sizes the history offers: 25 by default, with 25, 50 and 100 as the choices.</summary>
public static class PublishingHistoryPaging
{
    public const int DefaultPageSize = 25;

    public static IReadOnlyList<int> PageSizes { get; } = [25, 50, 100];

    /// <summary>The longest title filter accepted; anything longer is not a title.</summary>
    public const int MaximumTitleLength = 200;
}

public sealed record PublishingHistoryFilter(PublishingDestination? Destination, string? Status, string? Title);

/// <summary>Where one history record sits in the newest-first order: enough to fetch it, nothing more.</summary>
public sealed record PublishingHistoryKey(PublishingDestination Destination, Guid Id, DateTimeOffset AtUtc);

/// <summary>
/// One history record. For a Kindle send <see cref="Attempts"/> holds every attempt of that delivery (the latest is
/// <see cref="DeliveryAttempt"/>), so the earlier ones stay visible with the record that supersedes them.
/// </summary>
public sealed record PublishingHistoryItem(
    PublishingDestination Destination,
    LibraryImportView? LibraryImport,
    AudiobookshelfDeliveryView? Delivery,
    DeliveryAttemptView? DeliveryAttempt,
    IReadOnlyList<DeliveryAttemptView> Attempts);

public sealed record PublishingHistoryPage(IReadOnlyList<PublishingHistoryItem> Items, int TotalCount, int Page, int PageSize);

/// <summary>
/// Finds the records on one page of the history. Both calls run in the database: the count and the requested page are
/// computed there under the filter, newest first, so the host never loads the whole history to show a page of it.
/// </summary>
public interface IPublishingHistoryIndex
{
    Task<int> CountAsync(PublishingHistoryFilter filter, CancellationToken cancellationToken);

    Task<IReadOnlyList<PublishingHistoryKey>> PageAsync(
        PublishingHistoryFilter filter, int skip, int take, CancellationToken cancellationToken);
}

/// <summary>
/// The completed-publishing history below the current work: resolved CWA imports, Audiobookshelf deliveries and Kindle sends,
/// newest first, filtered and paged in the database. Reads only; retention and cleanup are untouched.
/// </summary>
public sealed class PublishingHistoryService(
    IPublishingHistoryIndex index,
    ILibraryImportRepository libraryImports,
    IAudiobookshelfDeliveryRepository deliveries,
    IDeliveryAttemptRepository deliveryAttempts)
{
    public async Task<PublishingHistoryPage> ListAsync(
        PublishingHistoryFilter filter, int page, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!PublishingHistoryPaging.PageSizes.Contains(pageSize))
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "The page size must be one of the offered sizes.");
        }

        var total = await index.CountAsync(filter, cancellationToken);
        // A page past the end (records were removed, or the filter narrowed) shows the last page instead of an empty one.
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var effectivePage = Math.Min(page, lastPage);
        var keys = await index.PageAsync(filter, (effectivePage - 1) * pageSize, pageSize, cancellationToken);

        var imports = (await libraryImports.ListByIdsAsync(IdsFor(keys, PublishingDestination.Cwa), cancellationToken))
            .ToDictionary(view => view.Id);
        var audiobooks = (await deliveries.ListByIdsAsync(IdsFor(keys, PublishingDestination.Audiobookshelf), cancellationToken))
            .ToDictionary(view => view.Id);
        var attempts = await deliveryAttempts.ListChainsForAsync(IdsFor(keys, PublishingDestination.Kindle), cancellationToken);

        var items = new List<PublishingHistoryItem>(keys.Count);
        foreach (var key in keys)
        {
            // A record that vanished between the two queries (the destination's rows are never deleted by this feature, but
            // another request may have changed one) is skipped rather than shown wrongly; the next load is correct.
            switch (key.Destination)
            {
                case PublishingDestination.Cwa when imports.TryGetValue(key.Id, out var import):
                    items.Add(new PublishingHistoryItem(key.Destination, import, null, null, []));
                    break;
                case PublishingDestination.Audiobookshelf when audiobooks.TryGetValue(key.Id, out var delivery):
                    items.Add(new PublishingHistoryItem(key.Destination, null, delivery, null, []));
                    break;
                case PublishingDestination.Kindle:
                    var latest = attempts.FirstOrDefault(attempt => attempt.Id == key.Id);
                    if (latest is not null)
                    {
                        items.Add(new PublishingHistoryItem(key.Destination, null, null, latest,
                            [.. attempts.Where(attempt => attempt.DeliveryId == latest.DeliveryId).OrderByDescending(attempt => attempt.AttemptNumber)]));
                    }

                    break;
            }
        }

        return new PublishingHistoryPage(items, total, effectivePage, pageSize);
    }

    private static Guid[] IdsFor(IReadOnlyList<PublishingHistoryKey> keys, PublishingDestination destination) =>
        [.. keys.Where(key => key.Destination == destination).Select(key => key.Id)];
}
