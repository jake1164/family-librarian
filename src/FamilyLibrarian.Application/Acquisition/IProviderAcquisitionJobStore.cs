using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

/// <param name="JobId">The local acquisition that produced the file.</param>
/// <param name="FileDiscarded">Whether that file was destroyed, rejected or ruled out, so nothing will be made of it.</param>
public sealed record CurrentAcquisition(Guid JobId, bool FileDiscarded);

public interface IProviderAcquisitionJobStore
{
    Task<ProviderAcquisitionJob?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Refreshes a tracked job after waiting for its submission reservation; false if it was deleted.</summary>
    Task<bool> ReloadAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken);

    /// <summary>
    /// Idempotency-key replay lookup (protocol v2 §8): a retried submit for
    /// the same provider using the same key must resolve to the same job
    /// row, never insert a duplicate.
    /// </summary>
    Task<ProviderAcquisitionJob?> FindByIdempotencyKeyAsync(
        Guid externalProviderId, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>
    /// The background poller's due-work query: every job whose
    /// <see cref="ProviderAcquisitionJob.NextPollAtUtc"/> has arrived,
    /// including ones that existed before a Family Librarian restart — this
    /// is what makes restart recovery real rather than merely intended.
    /// </summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListDueForPollAsync(
        DateTimeOffset asOfUtc, int maximumCount, CancellationToken cancellationToken);

    /// <summary>
    /// Administrator-only work queue for provider jobs that are explicitly
    /// waiting on a human interaction. The returned job is the durable
    /// interaction record; no browser URL or provider credential is included
    /// in its client projection.
    /// </summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListWaitingForInteractionAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Whether any job of this provider left <see cref="ProviderAcquisitionJobLifecycleState.Waiting"/>
    /// within the given window — HUMAN-ACQ-1's quiescence check (a provider actively
    /// draining its queue should not trigger a fresh alert for the next job in line).
    /// </summary>
    Task<bool> HasLeftWaitingSinceAsync(Guid externalProviderId, DateTimeOffset sinceUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Every member job of one automatic audiobook part set, in part order.
    /// </summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListByPartSetAsync(
        Guid partSetId, CancellationToken cancellationToken);

    void Add(ProviderAcquisitionJob job);

    /// <summary>Credential-free facts for every nonterminal external job, including jobs recovered after restart.</summary>
    Task<IReadOnlyList<SourceJobActivity>> ListSourceActivityAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SourceJobActivity>>([]);

    /// <summary>Every job of one request in any state, oldest first. Read-only: the result is not tracked for saving.</summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderAcquisitionJob>>([]);

    /// <summary>
    /// For each of these formats that has a received file, the local acquisition that produced the newest one: the file
    /// the format's progress describes. Formats whose newest file came from no recorded acquisition are absent.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, CurrentAcquisition>> ListCurrentAcquisitionsAsync(
        IReadOnlyCollection<Guid> requestFormatIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CurrentAcquisition>>(new Dictionary<Guid, CurrentAcquisition>());

    /// <summary>Jobs for this format that have not finished: queued, running or waiting on a person.</summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListActiveForFormatAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderAcquisitionJob>>([]);

    /// <summary>Fresh state for an acquisition decision, independent of any jobs previously tracked by this command.</summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListActiveForFormatSnapshotAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
        ListActiveForFormatAsync(requestFormatId, cancellationToken);

    /// <summary>Jobs that have a provider-side job id, in any state: what an administrator reset must ask providers to release.</summary>
    Task<IReadOnlyList<ProviderAcquisitionJob>> ListWithProviderJobAsync(int maximumCount, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderAcquisitionJob>>([]);

    /// <summary>
    /// The lifecycle state of each of these jobs, plus every other member of any audiobook set they belong to. Read-only,
    /// for working out whether a ledger row's download is still running.
    /// </summary>
    Task<IReadOnlyList<AttemptJobFacts>> ListAttemptJobFactsAsync(
        IReadOnlyCollection<Guid> jobIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AttemptJobFacts>>([]);

    /// <summary>
    /// Unfinished jobs, not yet withdrawn, whose requested format no active participant wants any more, with why. Jobs
    /// already receiving files are left out: their copy is being delivered, not wasted. Read from stored request and
    /// participant facts, so it needs no event to have been seen and survives a restart.
    /// </summary>
    Task<IReadOnlyList<ProviderJobWithoutDemand>> ListWithoutDemandAsync(int maximumCount, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderJobWithoutDemand>>([]);

    /// <summary>Settles the withdrawal atomically with checking the source registration used for the no-receipt reply.</summary>
    Task<bool> TrySettleWithdrawalWithoutReceiptAsync(
        ProviderAcquisitionJob job, uint providerVersion, string evidence, DateTimeOffset atUtc, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record ProviderJobWithoutDemand(ProviderAcquisitionJob Job, ProviderJobWithdrawalReason Reason);

public sealed record SourceJobActivity(string ProviderId, Guid RequestFormatId,
    ProviderAcquisitionJobLifecycleState State, string? Phase, bool NeedsInteraction);
