using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>Persistence boundary for the append-only provider lookup ledger.</summary>
public interface IProviderAttemptRepository
{
    Task<IReadOnlyList<ProviderAttempt>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>
    /// The request's whole ledger for the history projection: read-only (nothing is tracked), oldest-to-newest order is the
    /// caller's to impose. This is the one read that is not bounded by the page asked for; see
    /// <see cref="ProviderActivityService"/>.
    /// </summary>
    Task<IReadOnlyList<ProviderAttempt>> ListLedgerForHistoryAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>
    /// One page, newest first, of the lookups from <paramref name="firstEntryId"/> through <paramref name="lastEntryId"/> in
    /// the same request, format and source: a repeat group's members. Reads only that page and a count (the stream's
    /// (format, source, time) index bounds the range). Null when either record is not in the request, they are not the same
    /// format and source, or the first is after the last. A page past the end returns the last page.
    /// </summary>
    Task<ProviderAttemptRunPage?> ListRunPageAsync(
        Guid requestId, Guid firstEntryId, Guid lastEntryId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Recent entries from the append-only source lookup ledger, for
    /// the administrator's cross-request operational view.</summary>
    Task<IReadOnlyList<ProviderAttempt>> ListRecentAsync(int maximumCount, CancellationToken cancellationToken);

    Task<ProviderAttempt?> FindLatestForFormatAsync(
        Guid requestFormatId,
        string providerId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns the most recent lookup for each provider. This keeps a source
    /// health indicator current without discarding the request-level ledger.
    /// </summary>
    Task<IReadOnlyList<ProviderAttempt>> ListLatestByProviderAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// The newest lookups across providers with nothing collapsed, so source
    /// health can tell a repeated failure from a one-off. Defaults to the
    /// latest lookup per provider for stores that cannot do better.
    /// </summary>
    Task<IReadOnlyList<ProviderAttempt>> ListRecentForHealthAsync(
        int maximumCount, CancellationToken cancellationToken) =>
        ListLatestByProviderAsync(cancellationToken);

    void Add(ProviderAttempt attempt);

    /// <summary>The remembered search variants for one requested format and provider (AUTOFIND 2b). Tracked, so a change is saved with the ledger.</summary>
    Task<IReadOnlyList<SearchVariantAttempt>> ListVariantAttemptsAsync(
        Guid requestFormatId, string providerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchVariantAttempt>>([]);

    /// <summary>Every remembered variant for a request, for the administrator's summary.</summary>
    Task<IReadOnlyList<SearchVariantAttempt>> ListVariantAttemptsForRequestAsync(
        Guid requestId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchVariantAttempt>>([]);

    void AddVariantAttempt(SearchVariantAttempt attempt)
    {
    }

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>A page of a run of lookups: the rows (newest first), how many the run holds, and the page actually returned.</summary>
public sealed record ProviderAttemptRunPage(IReadOnlyList<ProviderAttempt> Rows, int Total, int Page);
