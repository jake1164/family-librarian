using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Acquisition;

public sealed class AcquisitionLimitStore(AppDbContext database) : IAcquisitionLimitStore
{
    /// <summary>Distinct from the per-Work request lock (831704) and the catalog write lock (831705).</summary>
    private const int AdmissionLockNamespace = 831706;

    // Untracked on purpose: a long background scope must see a pause or a new limit saved a moment ago.
    public Task<AcquisitionControlSettings?> ReadSettingsAsync(CancellationToken cancellationToken) =>
        database.AcquisitionControlSettings.AsNoTracking()
            .SingleOrDefaultAsync(settings => settings.Id == AcquisitionControlSettings.SingletonId, cancellationToken);

    public async Task<AcquisitionControlSettings> GetSettingsForUpdateAsync(
        DateTimeOffset atUtc, CancellationToken cancellationToken)
    {
        var settings = await database.AcquisitionControlSettings
            .SingleOrDefaultAsync(row => row.Id == AcquisitionControlSettings.SingletonId, cancellationToken);
        if (settings is null)
        {
            settings = new AcquisitionControlSettings(atUtc);
            database.AcquisitionControlSettings.Add(settings);
        }

        return settings;
    }

    public Task<UserAcquisitionAllowance?> ReadAllowanceAsync(Guid userId, CancellationToken cancellationToken) =>
        database.UserAcquisitionAllowances.AsNoTracking()
            .SingleOrDefaultAsync(allowance => allowance.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<UserAcquisitionAllowance>> ListAllowancesAsync(CancellationToken cancellationToken) =>
        await database.UserAcquisitionAllowances.AsNoTracking().ToArrayAsync(cancellationToken);

    public Task<UserAcquisitionAllowance?> FindAllowanceForUpdateAsync(Guid userId, CancellationToken cancellationToken) =>
        database.UserAcquisitionAllowances.SingleOrDefaultAsync(allowance => allowance.UserId == userId, cancellationToken);

    public void AddAllowance(UserAcquisitionAllowance allowance) => database.UserAcquisitionAllowances.Add(allowance);

    public void RemoveAllowance(UserAcquisitionAllowance allowance) => database.UserAcquisitionAllowances.Remove(allowance);

    public Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Users.AnyAsync(user => user.Id == userId, cancellationToken);

    public Task<int> CountChargesAsync(DateTimeOffset sinceUtc, Guid? userId, CancellationToken cancellationToken)
    {
        var charges = database.AcquisitionCharges.Where(charge => charge.ChargedAtUtc >= sinceUtc);
        if (userId is { } account)
        {
            charges = charges.Where(charge => charge.UserId == account);
        }

        return charges.CountAsync(cancellationToken);
    }

    public void AddCharge(AcquisitionCharge charge) => database.AcquisitionCharges.Add(charge);

    public async Task<IReadOnlyDictionary<Guid, Guid>> GetChargedUsersAsync(
        IReadOnlyCollection<Guid> requestFormatIds, CancellationToken cancellationToken) =>
        await database.AcquisitionCharges.AsNoTracking()
            .Where(charge => requestFormatIds.Contains(charge.RequestFormatId))
            .ToDictionaryAsync(charge => charge.RequestFormatId, charge => charge.UserId, cancellationToken);

    public async Task<IReadOnlyList<OpenAcquisition>> ListOpenAcquisitionsAsync(CancellationToken cancellationToken)
    {
        var rows = await database.RequestFormats.AsNoTracking()
            .Where(format => format.Status == RequestFormatStatus.Requested &&
                (format.Request.Status == RequestStatus.PendingAcquisition ||
                    format.Request.Status == RequestStatus.NeedsReview))
            .Select(format => new
            {
                format.Id,
                format.RequestId,
                format.Request.UserId,
                format.MediaType,
                format.Request.Status,
                format.Request.ReviewCategory,
                format.AwaitingSourceSinceUtc,
                format.AcquisitionFailedAtUtc,
                ChargedUserId = database.AcquisitionCharges
                    .Where(charge => charge.RequestFormatId == format.Id)
                    .Select(charge => (Guid?)charge.UserId)
                    .FirstOrDefault(),
                Participants = format.Request.Participants
                    .Select(participant => new OpenAcquisitionParticipant(
                        participant.UserId, participant.WantsEbook, participant.WantsAudiobook,
                        participant.JoinedAtUtc, participant.WithdrawnAtUtc))
                    .ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return rows.Select(row => new OpenAcquisition(
            row.Id, row.RequestId, row.UserId, row.MediaType, row.Status, row.ReviewCategory,
            row.AwaitingSourceSinceUtc, row.AcquisitionFailedAtUtc, row.ChargedUserId, row.Participants)).ToArray();
    }

    public async Task<IReadOnlyList<Guid>> ListFormatIdsWithRunningJobsAsync(CancellationToken cancellationToken) =>
        await database.ProviderAcquisitionJobs.AsNoTracking()
            .Where(job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running)
            .Select(job => job.RequestFormatId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListFormatIdsWithLiveFileAsync(
        IReadOnlyCollection<Guid> formatIds, CancellationToken cancellationToken) =>
        await database.MediaAssets.AsNoTracking()
            .Where(asset => formatIds.Contains(asset.AssociatedRequestFormatId) &&
                asset.StorageState != MediaAssetStorageState.Unmatched &&
                asset.StorageState != MediaAssetStorageState.Rejected &&
                asset.StorageState != MediaAssetStorageState.Destroyed)
            .Select(asset => asset.AssociatedRequestFormatId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListFormatIdsWithFailedDeliveryAsync(
        IReadOnlyCollection<Guid> formatIds, CancellationToken cancellationToken)
    {
        var assets = database.MediaAssets.AsNoTracking()
            .Where(asset => formatIds.Contains(asset.AssociatedRequestFormatId));
        var ebooks = await assets
            .Where(asset => database.LibraryImports.Any(import =>
                import.AssetId == asset.Id && import.Status == LibraryImportStatus.Failed))
            .Select(asset => asset.AssociatedRequestFormatId)
            .ToArrayAsync(cancellationToken);
        var audiobooks = await assets
            .Where(asset => database.Deliveries.Any(delivery =>
                (delivery.Status == AudiobookshelfDeliveryStatus.Failed || delivery.Status == AudiobookshelfDeliveryStatus.NeedsReview) &&
                (delivery.AssetId == asset.Id || asset.BundleId != null && delivery.BundleId == asset.BundleId)))
            .Select(asset => asset.AssociatedRequestFormatId)
            .ToArrayAsync(cancellationToken);
        return ebooks.Concat(audiobooks).Distinct().ToArray();
    }

    // A held copy waiting for a person, or a dramatized copy kept in reserve: something was found for this format.
    public Task<bool> HasUnresolvedHeldFileAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
        database.MediaAssets.AnyAsync(
            asset => asset.AssociatedRequestFormatId == requestFormatId &&
                (asset.StorageState == MediaAssetStorageState.Unmatched ||
                    asset.StorageState == MediaAssetStorageState.Rejected) &&
                (asset.RuledOutAtUtc == null ||
                    asset.IdentityHoldCode == EvidenceReasonCodes.IdentityHold.DramatizedAdaptation),
            cancellationToken);

    public Task LockAdmissionAsync(CancellationToken cancellationToken)
    {
        // A transaction-scoped lock outside a transaction would be released at once and protect nothing.
        if (database.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The admission lock must be taken inside a transaction.");
        }

        return database.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({AdmissionLockNamespace}, {0})", cancellationToken);
    }

    public async Task<TResult> InAdmissionScopeAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (database.Database.CurrentTransaction is not null)
        {
            await LockAdmissionAsync(cancellationToken);
            return await operation(cancellationToken);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockAdmissionAsync(cancellationToken);
        var result = await operation(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => database.SaveChangesAsync(cancellationToken);
}
