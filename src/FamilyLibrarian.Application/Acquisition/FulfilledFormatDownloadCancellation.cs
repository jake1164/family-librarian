using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Once a request format is in the library, any other provider still downloading it is only spending bandwidth (and
/// on a metered source, quota) on a copy the duplicate check would then discard. This withdraws every job for that
/// format that has not finished, including one waiting on a person, whose verification nobody needs now.
/// </summary>
/// <remarks>
/// The withdrawal is recorded durably and carried out by the background poller (see <see cref="ProviderJobWithdrawalService"/>),
/// so a provider that cannot be reached right now is asked again, not forgotten. A job whose add was already sent is
/// not recalled and keeps holding its format until the provider says what happened; the publishing duplicate check still
/// catches a copy that arrives anyway.
/// </remarks>
public sealed class FulfilledFormatDownloadCancellation(
    IProviderAcquisitionJobStore jobs,
    ProviderJobWithdrawalService withdrawals)
{
    /// <param name="deliveredAssetIds">
    /// The file(s) that fulfilled the format. The job that produced them is still finishing when publishing runs (it is
    /// marked complete only after its files are evaluated), so it must not be withdrawn as though it were a rival copy.
    /// </param>
    public async Task CancelRemainingAsync(
        Guid requestFormatId, IReadOnlyCollection<Guid> deliveredAssetIds, CancellationToken cancellationToken)
    {
        var active = await jobs.ListActiveForFormatAsync(requestFormatId, cancellationToken);
        foreach (var job in active.Where(job =>
                     !job.Outputs.Any(output => output.MediaAssetId is { } assetId && deliveredAssetIds.Contains(assetId))))
        {
            await withdrawals.RequestAsync(job, ProviderJobWithdrawalReason.FormatFulfilled, cancellationToken);
        }
    }
}
