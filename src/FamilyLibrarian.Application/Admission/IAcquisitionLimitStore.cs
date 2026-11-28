using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Admission;

/// <summary>One requested format of an open request, with what is needed to count it and to say whose it is.</summary>
public sealed record OpenAcquisition(
    Guid RequestFormatId,
    Guid RequestId,
    Guid RequestUserId,
    RequestMediaType MediaType,
    RequestStatus RequestStatus,
    RequestReviewCategory? ReviewCategory,
    DateTimeOffset? AwaitingSourceSinceUtc,
    DateTimeOffset? AcquisitionFailedAtUtc,
    Guid? ChargedUserId,
    IReadOnlyList<OpenAcquisitionParticipant> Participants)
{
    /// <summary>Whether this format uses outstanding capacity. Only a format waiting for any source to exist does not.</summary>
    public bool UsesCapacity => AwaitingSourceSinceUtc is null;

    /// <summary>
    /// The one account this acquisition is counted against: the account charged for it while it still wants it, otherwise
    /// the earliest account that does. Others sharing the request use no capacity of their own.
    /// </summary>
    public Guid OwnerUserId
    {
        get
        {
            var wanting = Participants
                .Where(participant => participant.WithdrawnAtUtc is null &&
                    (MediaType == RequestMediaType.Ebook ? participant.WantsEbook : participant.WantsAudiobook))
                .OrderBy(participant => participant.JoinedAtUtc)
                .ThenBy(participant => participant.UserId)
                .Select(participant => participant.UserId)
                .ToArray();
            if (ChargedUserId is { } charged && wanting.Contains(charged))
            {
                return charged;
            }

            return wanting.Length > 0 ? wanting[0] : RequestUserId;
        }
    }
}

public sealed record OpenAcquisitionParticipant(
    Guid UserId, bool WantsEbook, bool WantsAudiobook, DateTimeOffset JoinedAtUtc, DateTimeOffset? WithdrawnAtUtc);

/// <summary>Persistence behind acquisition limits, admission and the capacity views.</summary>
public interface IAcquisitionLimitStore
{
    /// <summary>The saved controls as they are in the database now (never a cached tracked row), or null before anything was saved.</summary>
    Task<AcquisitionControlSettings?> ReadSettingsAsync(CancellationToken cancellationToken);

    /// <summary>The tracked row to change, added when there is none. Call inside <see cref="InAdmissionScopeAsync{TResult}"/>.</summary>
    Task<AcquisitionControlSettings> GetSettingsForUpdateAsync(DateTimeOffset atUtc, CancellationToken cancellationToken);

    Task<UserAcquisitionAllowance?> ReadAllowanceAsync(Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<UserAcquisitionAllowance>> ListAllowancesAsync(CancellationToken cancellationToken);

    Task<UserAcquisitionAllowance?> FindAllowanceForUpdateAsync(Guid userId, CancellationToken cancellationToken);

    void AddAllowance(UserAcquisitionAllowance allowance);

    void RemoveAllowance(UserAcquisitionAllowance allowance);

    Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Acquisitions charged since <paramref name="sinceUtc"/>, for one account or (null) the whole household.</summary>
    Task<int> CountChargesAsync(DateTimeOffset sinceUtc, Guid? userId, CancellationToken cancellationToken);

    void AddCharge(AcquisitionCharge charge);

    /// <summary>The account charged for each of these formats; one accepted before the ledger existed is absent.</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> GetChargedUsersAsync(
        IReadOnlyCollection<Guid> requestFormatIds, CancellationToken cancellationToken);

    /// <summary>Every requested, undelivered format of every open request, whether or not it uses capacity.</summary>
    Task<IReadOnlyList<OpenAcquisition>> ListOpenAcquisitionsAsync(CancellationToken cancellationToken);

    /// <summary>Formats with a provider job that is queued or running. A job waiting on a person holds no workflow slot.</summary>
    Task<IReadOnlyList<Guid>> ListFormatIdsWithRunningJobsAsync(CancellationToken cancellationToken);

    /// <summary>Of these formats, those with a file that is usable, published or still being checked.</summary>
    Task<IReadOnlyList<Guid>> ListFormatIdsWithLiveFileAsync(IReadOnlyCollection<Guid> formatIds, CancellationToken cancellationToken);

    /// <summary>Of these formats, those whose delivery to the library failed.</summary>
    Task<IReadOnlyList<Guid>> ListFormatIdsWithFailedDeliveryAsync(IReadOnlyCollection<Guid> formatIds, CancellationToken cancellationToken);

    /// <summary>Whether a held or rejected file of this format still waits for a person or a decision.</summary>
    Task<bool> HasUnresolvedHeldFileAsync(Guid requestFormatId, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the household-wide admission lock inside the caller's open transaction, held until it ends. Every check that
    /// leads to new capacity use holds it. Always taken after the per-Work request lock, never before.
    /// </summary>
    Task LockAdmissionAsync(CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="operation"/> holding the admission lock, in the current transaction or a new one.</summary>
    Task<TResult> InAdmissionScopeAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
