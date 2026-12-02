using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Requests;

/// <summary>The persistence boundary for book requests.</summary>
public interface IRequestRepository
{
    Task<bool> WorkExistsAsync(Guid workId, CancellationToken cancellationToken);

    /// <summary>
    /// All household outstanding requests for one Work, used by shared-request resolution.
    /// </summary>
    Task<IReadOnlyList<BookRequest>> GetActiveRequestsForWorkAsync(
        Guid userId,
        Guid workId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Loads a request the given user owns, with its formats and history. Returns
    /// <see langword="null"/> for another user's request, so a caller cannot
    /// distinguish "not yours" from "does not exist".
    /// </summary>
    Task<BookRequest?> FindOwnedRequestAsync(
        Guid requestId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<BookRequestView>> ListForUserAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<BookRequestView?> FindViewAsync(
        Guid requestId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminBookRequestView>> ListForAdminAsync(
        RequestStatus? status,
        CancellationToken cancellationToken);

    /// <summary>Counts a status for the administrator attention summary.</summary>
    Task<int> CountForAdminAsync(
        RequestStatus status,
        CancellationToken cancellationToken) =>
        Task.FromResult(0);

    Task<BookRequest?> FindRequestForAdminAsync(
        Guid requestId,
        CancellationToken cancellationToken);

    /// <summary>
    /// A small, bounded batch of requests eligible for automatic acquisition. A request whose only outstanding formats
    /// are in <paramref name="excludedFormatIds"/> is left out, so work that cannot proceed never fills the batch.
    /// With <paramref name="includeNeedsReview"/>, this also includes a
    /// preference review so an independently requested, unreviewed format can
    /// still progress. This is a server-only background-work query; it never
    /// exposes requester identity to a provider.
    /// </summary>
    Task<IReadOnlyList<BookRequest>> ListPendingForAutomaticFulfillmentAsync(
        int maximumCount,
        CancellationToken cancellationToken,
        bool includeNeedsReview = false,
        bool includeProviderDisagreementReviews = false,
        bool includeSpentBudgetReviews = false,
        bool orderByLeastRecentlyAttempted = false,
        IReadOnlyCollection<Guid>? excludedFormatIds = null) =>
        Task.FromResult<IReadOnlyList<BookRequest>>([]);

    /// <summary>
    /// Whether any provider is already downloading a copy for this format (queued or running). A second source must
    /// not start a parallel download of the same book; a job waiting on a person (for example a verification
    /// challenge) does not count, so it cannot hold every other source back indefinitely.
    /// </summary>
    Task<bool> HasDownloadInProgressAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    /// <summary>
    /// Whether this requested format already has a file that is usable or still being checked. A file that was held
    /// for identity, rejected or destroyed does not count: it must not stop the search for another copy.
    /// </summary>
    Task<bool> HasAcquiredArtifactAsync(
        Guid requestFormatId,
        CancellationToken cancellationToken) =>
        Task.FromResult(false);

    Task<AdminBookRequestView?> FindAdminViewAsync(
        Guid requestId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Full entities in <paramref name="status"/>, optionally restricted to ones
    /// with a prior <see cref="Domain.Acquisition.ProviderAttempt"/> against
    /// <paramref name="providerId"/>. Backs the admin manual-recheck action —
    /// never exposed to requesters.
    /// </summary>
    Task<IReadOnlyList<BookRequest>> ListForManualRecheckAsync(
        RequestStatus status,
        string? providerId,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BookRequest>>([]);

    void AddRequest(BookRequest request);

    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="operation"/> in a transaction that holds a lock scoped
    /// to this Work across all users.
    /// </summary>
    /// <remarks>
    /// Serializes create, join, and withdrawal for all requesters of the same Work.
    /// A unique partial index also prevents two active ordinary aggregates.
    /// </remarks>
    Task<TResult> InCreateRequestScopeAsync<TResult>(
        Guid userId,
        Guid workId,
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken);
}
