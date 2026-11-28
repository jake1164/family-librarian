using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Infrastructure.Tests.Admission;

/// <summary>
/// An in-memory limit store. It has no transactions or locking, so it proves decisions only; atomicity is proven against
/// PostgreSQL in the Web tests.
/// </summary>
internal sealed class FakeAcquisitionLimitStore : IAcquisitionLimitStore
{
    public AcquisitionControlSettings? Settings { get; set; }

    public List<UserAcquisitionAllowance> Allowances { get; } = [];

    public List<AcquisitionCharge> Charges { get; } = [];

    public List<OpenAcquisition> Open { get; } = [];

    public HashSet<Guid> RunningJobFormats { get; } = [];

    public int AdmissionLocks { get; private set; }

    public Task<AcquisitionControlSettings?> ReadSettingsAsync(CancellationToken cancellationToken) => Task.FromResult(Settings);

    public Task<AcquisitionControlSettings> GetSettingsForUpdateAsync(DateTimeOffset atUtc, CancellationToken cancellationToken) =>
        Task.FromResult(Settings ??= new AcquisitionControlSettings(atUtc));

    public Task<UserAcquisitionAllowance?> ReadAllowanceAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Allowances.SingleOrDefault(allowance => allowance.UserId == userId));

    public Task<IReadOnlyList<UserAcquisitionAllowance>> ListAllowancesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<UserAcquisitionAllowance>>(Allowances.ToArray());

    public Task<UserAcquisitionAllowance?> FindAllowanceForUpdateAsync(Guid userId, CancellationToken cancellationToken) =>
        ReadAllowanceAsync(userId, cancellationToken);

    public void AddAllowance(UserAcquisitionAllowance allowance) => Allowances.Add(allowance);

    public void RemoveAllowance(UserAcquisitionAllowance allowance) => Allowances.Remove(allowance);

    public Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<int> CountChargesAsync(DateTimeOffset sinceUtc, Guid? userId, CancellationToken cancellationToken) =>
        Task.FromResult(Charges.Count(charge => charge.ChargedAtUtc >= sinceUtc && (userId is null || charge.UserId == userId)));

    public void AddCharge(AcquisitionCharge charge) => Charges.Add(charge);

    public Task<IReadOnlyDictionary<Guid, Guid>> GetChargedUsersAsync(
        IReadOnlyCollection<Guid> requestFormatIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, Guid>>(Charges
            .Where(charge => requestFormatIds.Contains(charge.RequestFormatId))
            .ToDictionary(charge => charge.RequestFormatId, charge => charge.UserId));

    public Task<IReadOnlyList<OpenAcquisition>> ListOpenAcquisitionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OpenAcquisition>>(Open.ToArray());

    public Task<IReadOnlyList<Guid>> ListFormatIdsWithRunningJobsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>(RunningJobFormats.ToArray());

    public Task<IReadOnlyList<Guid>> ListFormatIdsWithLiveFileAsync(
        IReadOnlyCollection<Guid> formatIds, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<IReadOnlyList<Guid>> ListFormatIdsWithFailedDeliveryAsync(
        IReadOnlyCollection<Guid> formatIds, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<bool> HasUnresolvedHeldFileAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task LockAdmissionAsync(CancellationToken cancellationToken)
    {
        AdmissionLocks++;
        return Task.CompletedTask;
    }

    public async Task<TResult> InAdmissionScopeAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
    {
        await LockAdmissionAsync(cancellationToken);
        return await operation(cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
