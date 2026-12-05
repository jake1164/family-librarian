using FamilyLibrarian.Application.Concurrency;
using FamilyLibrarian.Application.Publishing;
using Npgsql;

namespace FamilyLibrarian.Infrastructure.Publishing;

/// <summary>
/// Publish leases that hold across processes, using a PostgreSQL session-level advisory lock. Each lease keeps one dedicated,
/// non-pooled connection open for as long as it is held; the database releases the lock the moment that session ends, whether
/// the lease was disposed, the process crashed or the connection was cut. A subject whose lock can be taken therefore has
/// nobody working on it, which is what lets a delivery left "uploading" be recognised as abandoned instead of guessed at.
/// </summary>
/// <remarks>
/// <para>
/// This is deliberately not a general workflow or queue system: it answers one question, "is another publisher active on this
/// asset or bundle right now", for the supported deployment of one or more Family Librarian hosts sharing one PostgreSQL
/// database. A session-level lock needs a direct connection to PostgreSQL (a transaction-mode connection pooler such as
/// PgBouncer does not keep it).
/// </para>
/// <para>
/// Limit: if the lease's connection is lost while an upload is still running (a network failure between the host and the
/// database), PostgreSQL drops the lock although the upload continues. A later recheck can then see a free lease on an
/// "uploading" row and hold it for review. That outcome is safe, since a held delivery is never uploaded again without an
/// administrator's explicit confirmation, but it is a review, not a proof that nothing was sent.
/// </para>
/// </remarks>
public sealed class PostgresPublishLeaseProvider : IPublishLeaseProvider
{
    /// <summary>How long a waiting request pauses between attempts to take a lease another process holds.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private readonly KeyedAsyncLock<Guid> processGate = new();
    private readonly string connectionString;

    public PostgresPublishLeaseProvider(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // A pooled connection would return to the pool, and a session lock survives in a pooled session until it is reset.
        // A dedicated connection that is physically closed on release is what ends the lock.
        this.connectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            TcpKeepAlive = true
        }.ConnectionString;
    }

    public async Task<IAsyncDisposable> AcquireAsync(Guid subjectId, CancellationToken cancellationToken)
    {
        var gate = await processGate.AcquireAsync(subjectId, cancellationToken);
        try
        {
            while (true)
            {
                if (await TryTakeAsync(subjectId, cancellationToken) is { } connection)
                {
                    return new Lease(gate, connection);
                }

                await Task.Delay(PollInterval, cancellationToken);
            }
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    public async Task<IAsyncDisposable?> TryAcquireAsync(Guid subjectId, CancellationToken cancellationToken)
    {
        var gate = processGate.TryAcquire(subjectId);
        if (gate is null)
        {
            return null;
        }

        try
        {
            var connection = await TryTakeAsync(subjectId, cancellationToken);
            if (connection is null)
            {
                gate.Dispose();
                return null;
            }

            return new Lease(gate, connection);
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    /// <summary>The lock's key: the subject's 128 bits folded to the 64 the database takes. Only this feature uses this key space.</summary>
    internal static long KeyOf(Guid subjectId)
    {
        Span<byte> bytes = stackalloc byte[16];
        subjectId.TryWriteBytes(bytes);
        return BitConverter.ToInt64(bytes[..8]) ^ BitConverter.ToInt64(bytes[8..]);
    }

    private async Task<NpgsqlConnection?> TryTakeAsync(Guid subjectId, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", KeyOf(subjectId));
            var taken = (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
            if (taken)
            {
                return connection;
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    private sealed class Lease(IDisposable gate, NpgsqlConnection connection) : IAsyncDisposable
    {
        private int released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref released, 1) != 0)
            {
                return;
            }

            try
            {
                // Closing the dedicated, non-pooled connection ends the session, which releases the lock.
                await connection.DisposeAsync();
            }
            finally
            {
                gate.Dispose();
            }
        }
    }
}
