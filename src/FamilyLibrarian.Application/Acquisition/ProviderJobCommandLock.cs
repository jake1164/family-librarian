using FamilyLibrarian.Application.Concurrency;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Serializes everything that reads a provider's status for one job and applies it with an administrator's approval or
/// check of that job, within this host. An approval holds the format before the provider is asked; a poll that read the
/// status before the approval landed must not apply it over that hold, or release it while the call is in flight.
/// </summary>
internal static class ProviderJobCommandLock
{
    private static readonly KeyedAsyncLock<Guid> Jobs = new();

    public static Task<IDisposable> AcquireAsync(Guid jobId, CancellationToken cancellationToken) =>
        Jobs.AcquireAsync(jobId, cancellationToken);
}
