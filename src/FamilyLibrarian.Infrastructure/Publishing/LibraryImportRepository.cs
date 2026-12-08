using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Publishing;

public sealed class LibraryImportRepository(AppDbContext database) : ILibraryImportRepository
{
    public Task<LibraryImport?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        database.LibraryImports.FirstOrDefaultAsync(import => import.Id == id, cancellationToken);

    public Task<LibraryImport?> FindByAssetIdAsync(Guid assetId, CancellationToken cancellationToken) =>
        database.LibraryImports.FirstOrDefaultAsync(import => import.AssetId == assetId, cancellationToken);

    public async Task<IReadOnlyList<LibraryImportView>> ListRecentAsync(CancellationToken cancellationToken) =>
        await Project(database.LibraryImports).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<LibraryImportView>> ListUnresolvedAsync(CancellationToken cancellationToken) =>
        await Project(database.LibraryImports.Where(import => import.Status != LibraryImportStatus.Available))
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<LibraryImportView>> ListByIdsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? []
            : await Project(database.LibraryImports.Where(import => ids.Contains(import.Id))).ToArrayAsync(cancellationToken);

    /// <summary>
    /// The one projection of an import for display. <see cref="PublishingHistoryIndex"/> joins the same tables the same way, so a
    /// record it counts is a record this shows.
    /// </summary>
    private IQueryable<LibraryImportView> Project(IQueryable<LibraryImport> imports) =>
        from import in imports
        join asset in database.MediaAssets on import.AssetId equals asset.Id
        join format in database.RequestFormats on asset.AssociatedRequestFormatId equals format.Id
        join work in database.Works on asset.WorkId equals work.Id
        orderby import.CreatedAtUtc descending, import.Id descending
        select new LibraryImportView(
            import.Id,
            import.AssetId,
            format.RequestId,
            asset.WorkId,
            work.CanonicalTitle,
            asset.OriginalFilename,
            import.Status,
            import.ExternalBookId,
            import.FailureReason,
            import.CreatedAtUtc,
            import.CompletedAtUtc);

    public async Task<IReadOnlyList<Guid>> ListAwaitingVerificationIdsAsync(CancellationToken cancellationToken) =>
        await database.LibraryImports
            .Where(import => import.Status == LibraryImportStatus.AwaitingVerification)
            .Select(import => import.Id)
            .ToArrayAsync(cancellationToken);

    public async Task<CwaPublishOutcome?> FindLatestOutcomeAsync(CancellationToken cancellationToken)
    {
        // A publish still being handed over has no outcome yet. One awaiting verification has no completion time, so its
        // creation time orders it.
        var latest = await database.LibraryImports.AsNoTracking()
            .Where(import => import.Status != LibraryImportStatus.Publishing)
            .OrderByDescending(import => import.CompletedAtUtc ?? import.CreatedAtUtc)
            .Select(import => new { import.Status, At = import.CompletedAtUtc ?? import.CreatedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);
        return latest is null ? null : new CwaPublishOutcome(latest.Status, latest.At);
    }

    public void Add(LibraryImport import) => database.LibraryImports.Add(import);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
