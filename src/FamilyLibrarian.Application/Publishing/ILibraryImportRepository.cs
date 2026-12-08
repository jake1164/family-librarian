using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

public interface ILibraryImportRepository
{
    Task<LibraryImport?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<LibraryImport?> FindByAssetIdAsync(Guid assetId, CancellationToken cancellationToken);

    /// <summary>Every import, newest first (the Tasks dashboard).</summary>
    Task<IReadOnlyList<LibraryImportView>> ListRecentAsync(CancellationToken cancellationToken);

    /// <summary>Every import not yet <c>Available</c> (publishing, awaiting verification or failed): the current work.</summary>
    Task<IReadOnlyList<LibraryImportView>> ListUnresolvedAsync(CancellationToken cancellationToken);

    /// <summary>The named imports, for one page of the history. The caller supplies at most one page of ids.</summary>
    Task<IReadOnlyList<LibraryImportView>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Imports whose bytes were handed to CWA but whose catalog entry has not
    /// yet been observed. These are safe to verify again without re-sending
    /// the source file.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListAwaitingVerificationIdsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// How the most recent publish that reached an outcome went (confirmed, failed, or handed over and not yet seen in the
    /// catalog), or null when none has. A publish still in progress says nothing yet.
    /// </summary>
    Task<CwaPublishOutcome?> FindLatestOutcomeAsync(CancellationToken cancellationToken) =>
        Task.FromResult<CwaPublishOutcome?>(null);

    void Add(LibraryImport import);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record CwaPublishOutcome(LibraryImportStatus Status, DateTimeOffset AtUtc);
