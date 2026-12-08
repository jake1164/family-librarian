using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Publishing;

public sealed class AudiobookshelfDeliveryRepository(AppDbContext database) : IAudiobookshelfDeliveryRepository
{
    public Task<AudiobookshelfDelivery?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        database.Deliveries.FirstOrDefaultAsync(delivery => delivery.Id == id, cancellationToken);

    public Task<AudiobookshelfDelivery?> FindByAssetIdAsync(Guid assetId, CancellationToken cancellationToken) =>
        database.Deliveries.FirstOrDefaultAsync(delivery => delivery.AssetId == assetId, cancellationToken);

    public Task<AudiobookshelfDelivery?> FindByBundleIdAsync(Guid bundleId, CancellationToken cancellationToken) =>
        database.Deliveries.FirstOrDefaultAsync(delivery => delivery.BundleId == bundleId, cancellationToken);

    public async Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListRecentAsync(CancellationToken cancellationToken) =>
        await Project(database.Deliveries).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListUnresolvedAsync(CancellationToken cancellationToken) =>
        await Project(database.Deliveries.Where(delivery => delivery.Status != AudiobookshelfDeliveryStatus.Delivered))
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<AudiobookshelfDeliveryView>> ListByIdsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? []
            : await Project(database.Deliveries.Where(delivery => ids.Contains(delivery.Id))).ToArrayAsync(cancellationToken);

    /// <summary>
    /// The one projection of a delivery for display. A bundle delivery (e.g. a chaptered audiobook) has no AssetId of its own;
    /// it is represented by its first track, the same convention ManualImportResult uses for a bundle's "primary" asset.
    /// <see cref="PublishingHistoryIndex"/> joins the same tables the same way, so a record it counts is a record this shows.
    /// </summary>
    private IQueryable<AudiobookshelfDeliveryView> Project(IQueryable<AudiobookshelfDelivery> deliveries) =>
        from delivery in deliveries
        let representativeAssetId = delivery.AssetId ?? database.MediaAssets
            .Where(asset => asset.BundleId == delivery.BundleId && asset.BundleSequence == 1)
            .Select(asset => asset.Id)
            .FirstOrDefault()
        join asset in database.MediaAssets on representativeAssetId equals asset.Id
        join format in database.RequestFormats on asset.AssociatedRequestFormatId equals format.Id
        join work in database.Works on asset.WorkId equals work.Id
        orderby delivery.CreatedAtUtc descending, delivery.Id descending
        select new AudiobookshelfDeliveryView(
            delivery.Id,
            representativeAssetId,
            format.RequestId,
            asset.WorkId,
            work.CanonicalTitle,
            asset.OriginalFilename,
            delivery.Status,
            delivery.ExternalItemId,
            delivery.FailureReason,
            delivery.CreatedAtUtc,
            delivery.CompletedAtUtc);

    public async Task<IReadOnlyList<Guid>> ListAwaitingVerificationIdsAsync(CancellationToken cancellationToken) =>
        await database.Deliveries
            .Where(delivery => delivery.Status == AudiobookshelfDeliveryStatus.Verifying
                || delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview
                || delivery.Status == AudiobookshelfDeliveryStatus.Uploading)
            .Select(delivery => delivery.Id)
            .ToArrayAsync(cancellationToken);

    public async Task ReloadAsync(AudiobookshelfDelivery delivery, CancellationToken cancellationToken) =>
        await database.Entry(delivery).ReloadAsync(cancellationToken);

    public async Task<AudiobookshelfDeliveryOutcome?> FindLatestOutcomeAsync(CancellationToken cancellationToken)
    {
        // Only deliveries that reached an outcome count: one still uploading says nothing yet. A held delivery has no
        // completion time, so its creation time orders it.
        var latest = await database.Deliveries.AsNoTracking()
            .Where(delivery => delivery.Status != AudiobookshelfDeliveryStatus.Uploading
                && delivery.Status != AudiobookshelfDeliveryStatus.Verifying)
            .OrderByDescending(delivery => delivery.CompletedAtUtc ?? delivery.CreatedAtUtc)
            .Select(delivery => new { delivery.Status, At = delivery.CompletedAtUtc ?? delivery.CreatedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);
        return latest is null ? null : new AudiobookshelfDeliveryOutcome(latest.Status, latest.At);
    }

    public void Add(AudiobookshelfDelivery delivery) => database.Deliveries.Add(delivery);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
