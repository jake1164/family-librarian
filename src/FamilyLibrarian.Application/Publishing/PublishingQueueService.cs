using FamilyLibrarian.Application.Delivery;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>
/// Read-only composition of the admin Library Publishing queue: CWA imports,
/// Audiobookshelf deliveries, and Kindle delivery attempts.
/// <see cref="ListCurrentAsync"/> is the Publishing activity page's current work (everything unresolved, never paged);
/// the finished records are <see cref="PublishingHistoryService"/>'s. <see cref="ListAsync"/> is every record, for the Tasks
/// dashboard's counts.
/// </summary>
public sealed class PublishingQueueService(
    ILibraryImportRepository libraryImports,
    IAudiobookshelfDeliveryRepository deliveries,
    IDeliveryAttemptRepository deliveryAttempts)
{
    /// <summary>
    /// Everything not yet resolved, and nothing else: a CWA import not yet available, an Audiobookshelf delivery not yet
    /// delivered (waiting, failed or held for review), and a Kindle delivery whose latest attempt is neither received,
    /// sent-and-unconfirmed nor cancelled (with all of its attempts). Unresolved work is never trimmed, so it cannot be hidden.
    /// </summary>
    public async Task<PublishingQueueSnapshot> ListCurrentAsync(CancellationToken cancellationToken)
    {
        var imports = await libraryImports.ListUnresolvedAsync(cancellationToken);
        var deliveryList = await deliveries.ListUnresolvedAsync(cancellationToken);
        var kindleAttempts = await deliveryAttempts.ListUnresolvedAsync(cancellationToken);
        return new PublishingQueueSnapshot(imports, deliveryList, kindleAttempts);
    }

    public async Task<PublishingQueueSnapshot> ListAsync(CancellationToken cancellationToken)
    {
        var imports = await libraryImports.ListRecentAsync(cancellationToken);
        var deliveryList = await deliveries.ListRecentAsync(cancellationToken);
        var kindleAttempts = await deliveryAttempts.ListRecentAsync(cancellationToken);
        return new PublishingQueueSnapshot(imports, deliveryList, kindleAttempts);
    }
}

public sealed record PublishingQueueSnapshot(
    IReadOnlyList<LibraryImportView> LibraryImports,
    IReadOnlyList<AudiobookshelfDeliveryView> Deliveries,
    IReadOnlyList<DeliveryAttemptView> DeliveryAttempts);
