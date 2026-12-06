using System.Collections.Concurrent;

namespace FamilyLibrarian.Application.Providers;

/// <summary>
/// Holds each provider's last account answer in memory for a short while, so that pages and live updates do not read it
/// again and again. Nothing is stored. A failed read is held for the same while, and earlier facts are not kept past it.
/// </summary>
public sealed class ProviderAccountCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<Guid, Slot> slots = new();

    /// <param name="connection">
    /// What the answer depends on, such as the address and key in use. A change of it is a new read.
    /// </param>
    /// <param name="read">Returns null when the provider could not be read.</param>
    public async Task<ProviderAccountList?> GetAsync(
        Guid providerId, string connection, Func<DateTimeOffset> now, Func<Task<ProviderAccountList?>> read,
        CancellationToken cancellationToken)
    {
        var slot = slots.GetOrAdd(providerId, _ => new Slot());
        // One read per provider at a time: callers that arrive together share its answer.
        await slot.Gate.WaitAsync(cancellationToken);
        try
        {
            var asked = now();
            if (slot.Entry is { } held && held.Connection == connection &&
                asked >= held.ReadAt && asked - held.ReadAt < Lifetime)
            {
                return held.Accounts;
            }

            slot.Entry = null;
            var accounts = await read();
            // Aged from when it was asked for, so nothing is ever older than the lifetime.
            slot.Entry = new Entry(connection, asked, accounts);
            return accounts;
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    private sealed class Slot
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public Entry? Entry { get; set; }
    }

    private sealed record Entry(string Connection, DateTimeOffset ReadAt, ProviderAccountList? Accounts);
}
