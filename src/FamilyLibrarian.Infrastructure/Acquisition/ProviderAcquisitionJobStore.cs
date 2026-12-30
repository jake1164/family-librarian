using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Acquisition;

public sealed class ProviderAcquisitionJobStore(AppDbContext database) : IProviderAcquisitionJobStore
{
    public async Task<bool> ReloadAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        var entry = database.Entry(job);
        await entry.ReloadAsync(cancellationToken);
        return entry.State != EntityState.Detached;
    }

    public Task<ProviderAcquisitionJob?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        database.ProviderAcquisitionJobs
            .Include(job => job.Outputs)
            .FirstOrDefaultAsync(job => job.Id == id, cancellationToken);

    public Task<ProviderAcquisitionJob?> FindByIdempotencyKeyAsync(
        Guid externalProviderId, string idempotencyKey, CancellationToken cancellationToken) =>
        database.ProviderAcquisitionJobs
            .Include(job => job.Outputs)
            .FirstOrDefaultAsync(
                job => job.ExternalProviderId == externalProviderId && job.IdempotencyKey == idempotencyKey,
                cancellationToken);

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListDueForPollAsync(
        DateTimeOffset asOfUtc, int maximumCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCount);

        return await database.ProviderAcquisitionJobs
            .Include(job => job.Outputs)
            .Where(job => job.NextPollAtUtc != null && job.NextPollAtUtc <= asOfUtc)
            .OrderBy(job => job.NextPollAtUtc)
            .Take(maximumCount)
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListForRequestAsync(
        Guid requestId, CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs
            .AsNoTracking()
            .Where(job => job.RequestId == requestId)
            .OrderBy(job => job.CreatedAtUtc)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, CurrentAcquisition>> ListCurrentAcquisitionsAsync(
        IReadOnlyCollection<Guid> requestFormatIds, CancellationToken cancellationToken)
    {
        var rows = await database.MediaAssets
            .AsNoTracking()
            .Where(asset => requestFormatIds.Contains(asset.AssociatedRequestFormatId))
            .Select(asset => new
            {
                asset.AssociatedRequestFormatId,
                asset.CreatedAtUtc,
                asset.StorageState,
                asset.RuledOutAtUtc,
                AcquisitionJobId = database.Set<AcquisitionCandidate>()
                    .Where(candidate => candidate.Id == asset.SourceAcquisitionCandidateId)
                    .Select(candidate => (Guid?)candidate.AcquisitionJobId)
                    .FirstOrDefault()
            })
            .ToArrayAsync(cancellationToken);
        return rows
            .GroupBy(row => row.AssociatedRequestFormatId)
            .Select(group => new { FormatId = group.Key, Newest = group.OrderByDescending(row => row.CreatedAtUtc).First() })
            .Where(row => row.Newest.AcquisitionJobId is not null)
            .ToDictionary(
                row => row.FormatId,
                row => new CurrentAcquisition(
                    row.Newest.AcquisitionJobId!.Value,
                    row.Newest.RuledOutAtUtc is not null ||
                    row.Newest.StorageState is MediaAssetStorageState.Destroyed or MediaAssetStorageState.Rejected));
    }

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListWaitingForInteractionAsync(
        CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs
            .Where(job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting &&
                job.InteractionType != null && job.WithdrawalState != ProviderJobWithdrawalState.Pending)
            .OrderBy(job => job.InteractionExpiresAtUtc)
            .ThenBy(job => job.CreatedAtUtc)
            .ToArrayAsync(cancellationToken);

    public Task<bool> HasLeftWaitingSinceAsync(
        Guid externalProviderId, DateTimeOffset sinceUtc, CancellationToken cancellationToken) =>
        database.ProviderAcquisitionJobs.AnyAsync(
            job => job.ExternalProviderId == externalProviderId && job.LeftWaitingAtUtc != null &&
                job.LeftWaitingAtUtc >= sinceUtc,
            cancellationToken);

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListByPartSetAsync(
        Guid partSetId, CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs
            .Include(job => job.Outputs)
            .Where(job => job.PartSetId == partSetId)
            .OrderBy(job => job.PartNumber)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListWithProviderJobAsync(
        int maximumCount, CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs
            .Where(job => job.ProviderJobId != null)
            .OrderByDescending(job => job.CreatedAtUtc)
            .Take(maximumCount)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<AttemptJobFacts>> ListAttemptJobFactsAsync(
        IReadOnlyCollection<Guid> jobIds, CancellationToken cancellationToken)
    {
        if (jobIds.Count == 0)
        {
            return [];
        }

        var linked = await database.ProviderAcquisitionJobs
            .AsNoTracking()
            .Where(job => jobIds.Contains(job.Id))
            .Select(job => new AttemptJobFacts(job.Id, job.LifecycleState, job.PartSetId))
            .ToListAsync(cancellationToken);
        var setIds = linked.Where(fact => fact.PartSetId != null).Select(fact => fact.PartSetId!.Value).Distinct().ToArray();
        if (setIds.Length > 0)
        {
            linked.AddRange(await database.ProviderAcquisitionJobs
                .AsNoTracking()
                .Where(job => job.PartSetId != null && setIds.Contains(job.PartSetId.Value) && !jobIds.Contains(job.Id))
                .Select(job => new AttemptJobFacts(job.Id, job.LifecycleState, job.PartSetId))
                .ToListAsync(cancellationToken));
        }

        return linked;
    }

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListActiveForFormatAsync(
        Guid requestFormatId, CancellationToken cancellationToken) =>
        await ActiveForFormat(requestFormatId)
            .Include(job => job.Outputs)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListActiveForFormatSnapshotAsync(
        Guid requestFormatId, CancellationToken cancellationToken) =>
        await ActiveForFormat(requestFormatId).AsNoTracking().ToArrayAsync(cancellationToken);

    private IQueryable<ProviderAcquisitionJob> ActiveForFormat(Guid requestFormatId) =>
        database.ProviderAcquisitionJobs
            .Where(job => job.RequestFormatId == requestFormatId &&
                (job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                 job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running ||
                 job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting));

    public async Task<IReadOnlyList<ProviderJobWithoutDemand>> ListWithoutDemandAsync(
        int maximumCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCount);

        // Demand is "an active participant of the request wants this media type", read from the rows themselves. A job
        // that has staged a file or created a local acquisition is past this: that copy is arriving, not wasted.
        var candidates = await (
                from job in database.ProviderAcquisitionJobs
                join format in database.RequestFormats on job.RequestFormatId equals format.Id
                join request in database.BookRequests on format.RequestId equals request.Id
                where (job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                       job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running ||
                       job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting) &&
                      job.WithdrawalState == ProviderJobWithdrawalState.None &&
                      job.LocalAcquisitionJobId == null &&
                      !job.Outputs.Any(output => output.MediaAssetId != null)
                let wanted = request.Participants.Any(participant => participant.WithdrawnAtUtc == null &&
                    (format.MediaType == RequestMediaType.Ebook ? participant.WantsEbook : participant.WantsAudiobook))
                where !(wanted && format.Status == RequestFormatStatus.Requested &&
                        (request.Status == RequestStatus.PendingAcquisition || request.Status == RequestStatus.NeedsReview))
                select new
                {
                    Job = job,
                    RequestStatus = request.Status,
                    FormatStatus = format.Status,
                    Wanted = wanted
                })
            .OrderBy(candidate => candidate.Job.CreatedAtUtc)
            .ToArrayAsync(cancellationToken);

        var result = new List<ProviderJobWithoutDemand>();
        foreach (var candidate in candidates)
        {
            ProviderJobWithdrawalReason? reason =
                candidate.FormatStatus == RequestFormatStatus.Available ? ProviderJobWithdrawalReason.FormatFulfilled
                : candidate.FormatStatus != RequestFormatStatus.Requested ||
                  candidate.RequestStatus is not (RequestStatus.PendingAcquisition or RequestStatus.NeedsReview)
                    ? ProviderJobWithdrawalReason.RequestClosed
                : !candidate.Wanted ? ProviderJobWithdrawalReason.NoRemainingDemand
                : null;
            if (reason is { } found)
            {
                result.Add(new ProviderJobWithoutDemand(candidate.Job, found));
                if (result.Count == maximumCount)
                {
                    break;
                }
            }
        }

        return result;
    }

    public void Add(ProviderAcquisitionJob job) => database.ProviderAcquisitionJobs.Add(job);

    public async Task<IReadOnlyList<SourceJobActivity>> ListSourceActivityAsync(CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs.AsNoTracking()
            .Where(job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running ||
                job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting)
            .Select(job => new SourceJobActivity(job.ProviderId, job.RequestFormatId,
                job.LifecycleState, job.Phase, job.InteractionType != null))
            .ToArrayAsync(cancellationToken);

    public async Task<bool> TrySettleWithdrawalWithoutReceiptAsync(
        ProviderAcquisitionJob job, uint providerVersion, string evidence, DateTimeOffset atUtc, CancellationToken cancellationToken)
    {
        // Hold the row through the job save. Re-reading without a lock leaves a window for the registration to change.
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var versions = await database.Database.SqlQuery<long>($"""
            SELECT xmin::text::bigint
            FROM providers.external_providers
            WHERE id = {job.ExternalProviderId}
            FOR SHARE
            """).ToListAsync(cancellationToken);
        if (versions is not [var version] || version != providerVersion)
        {
            return false;
        }

        job.SettleWithdrawalCancelled(evidence, atUtc);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
