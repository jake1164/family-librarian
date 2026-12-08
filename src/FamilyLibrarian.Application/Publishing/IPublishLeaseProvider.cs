using FamilyLibrarian.Application.Concurrency;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>
/// Who may act on one publish subject (an asset or a bundle) right now. A lease is held for the whole of a publish, recheck or
/// retry, including the upload itself, and is released automatically if its holder dies. That is what makes a delivery left
/// "uploading" with a free lease provably abandoned: nobody holds the lease, so nobody is uploading it, in this process or in
/// any other one sharing the same lease source.
/// </summary>
public interface IPublishLeaseProvider
{
    /// <summary>Waits until the subject is free, then holds it until the returned lease is disposed.</summary>
    Task<IAsyncDisposable> AcquireAsync(Guid subjectId, CancellationToken cancellationToken);

    /// <summary>The lease if nobody holds the subject right now; null when another publisher does. Never waits for one.</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(Guid subjectId, CancellationToken cancellationToken);
}

/// <summary>
/// Leases that cover this process only. The default when nothing wider is registered, and the in-process half of the
/// database-backed provider: it stops a second request in the same process before it needs a database connection.
/// </summary>
public sealed class ProcessPublishLeaseProvider : IPublishLeaseProvider
{
    private readonly KeyedAsyncLock<Guid> gate = new();

    public async Task<IAsyncDisposable> AcquireAsync(Guid subjectId, CancellationToken cancellationToken) =>
        new Lease(await gate.AcquireAsync(subjectId, cancellationToken));

    public Task<IAsyncDisposable?> TryAcquireAsync(Guid subjectId, CancellationToken cancellationToken)
    {
        var held = gate.TryAcquire(subjectId);
        return Task.FromResult<IAsyncDisposable?>(held is null ? null : new Lease(held));
    }

    private sealed class Lease(IDisposable held) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            held.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
