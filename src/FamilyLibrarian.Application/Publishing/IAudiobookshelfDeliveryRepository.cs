using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

public interface IAudiobookshelfDeliveryRepository
{
    Task<AudiobookshelfDelivery?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<AudiobookshelfDelivery?> FindByAssetIdAsync(Guid assetId, CancellationToken cancellationToken);

    Task<AudiobookshelfDelivery?> FindByBundleIdAsync(Guid bundleId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListRecentAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Deliveries whose outcome still needs confirming: waiting for the library to list the item, held for review after an
    /// uncertain upload, or left in "uploading" by an attempt that never recorded its answer.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListAwaitingVerificationIdsAsync(CancellationToken cancellationToken);

    /// <summary>Re-reads the delivery from the store, so a decision made after another request finished is not made on stale state.</summary>
    Task ReloadAsync(AudiobookshelfDelivery delivery, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The most recent delivery that reached an outcome (delivered, failed or held), for the destination's readiness summary.</summary>
    Task<AudiobookshelfDeliveryOutcome?> FindLatestOutcomeAsync(CancellationToken cancellationToken) =>
        Task.FromResult<AudiobookshelfDeliveryOutcome?>(null);

    void Add(AudiobookshelfDelivery delivery);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record AudiobookshelfDeliveryOutcome(AudiobookshelfDeliveryStatus Status, DateTimeOffset AtUtc);
