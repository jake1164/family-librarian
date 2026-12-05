using FamilyLibrarian.Infrastructure.Publishing;
using FamilyLibrarian.Web.Tests.Harness;
using Npgsql;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The publish lease over a real PostgreSQL server. Each provider stands for one application host: its own in-process gate and its
/// own database sessions, sharing nothing with the other but the database. PostgreSQL takes advisory locks per session, so two
/// providers contend exactly as two processes would.
/// </summary>
[TestClass]
public sealed class PublishLeaseProviderTests
{
    private static async Task<string> NewDatabaseAsync()
    {
        if (PostgresFixture.UnavailableReason is not null)
        {
            Assert.Inconclusive(PostgresFixture.UnavailableReason);
        }

        return await PostgresFixture.CreateMigratedDatabaseAsync();
    }

    [TestMethod]
    public async Task AnotherHostCannotTakeALeaseThatIsHeldAndCanOnceItIsReleased()
    {
        var connection = await NewDatabaseAsync();
        var hostA = new PostgresPublishLeaseProvider(connection);
        var hostB = new PostgresPublishLeaseProvider(connection);
        var subject = Guid.NewGuid();

        var held = await hostA.TryAcquireAsync(subject, CancellationToken.None);
        Assert.IsNotNull(held);
        Assert.IsNull(await hostB.TryAcquireAsync(subject, CancellationToken.None), "Another host is uploading this item.");

        await using (var other = await hostB.TryAcquireAsync(Guid.NewGuid(), CancellationToken.None))
        {
            Assert.IsNotNull(other, "A different item is not affected.");
        }

        await held.DisposeAsync();

        await using var afterRelease = await hostB.TryAcquireAsync(subject, CancellationToken.None);
        Assert.IsNotNull(afterRelease);
    }

    [TestMethod]
    public async Task TheSameHostCannotTakeALeaseTwice()
    {
        var connection = await NewDatabaseAsync();
        var host = new PostgresPublishLeaseProvider(connection);
        var subject = Guid.NewGuid();

        await using var first = await host.TryAcquireAsync(subject, CancellationToken.None);

        Assert.IsNotNull(first);
        Assert.IsNull(await host.TryAcquireAsync(subject, CancellationToken.None));
    }

    [TestMethod]
    public async Task AWaitingRequestProceedsOnlyWhenTheOtherHostReleases()
    {
        var connection = await NewDatabaseAsync();
        var hostA = new PostgresPublishLeaseProvider(connection);
        var hostB = new PostgresPublishLeaseProvider(connection);
        var subject = Guid.NewGuid();
        var held = await hostA.AcquireAsync(subject, CancellationToken.None);

        var waiting = hostB.AcquireAsync(subject, CancellationToken.None);
        await Task.Delay(1_200);
        Assert.IsFalse(waiting.IsCompleted, "It must not upload alongside the host that holds the lease.");

        await held.DisposeAsync();
        await using var taken = await waiting.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.IsNotNull(taken);
    }

    [TestMethod]
    public async Task ACancelledWaitLeavesTheSubjectFreeForTheNextRequest()
    {
        var connection = await NewDatabaseAsync();
        var hostA = new PostgresPublishLeaseProvider(connection);
        var hostB = new PostgresPublishLeaseProvider(connection);
        var subject = Guid.NewGuid();
        var held = await hostA.AcquireAsync(subject, CancellationToken.None);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));

        await Assert.ThrowsAsync<TaskCanceledException>(() => hostB.AcquireAsync(subject, cancel.Token));
        await held.DisposeAsync();

        await using var afterwards = await hostB.TryAcquireAsync(subject, CancellationToken.None);
        Assert.IsNotNull(afterwards, "The abandoned wait left nothing locked behind it.");
    }

    [TestMethod]
    public async Task ALeaseIsFreedWhenItsHolderDiesWithoutReleasingIt()
    {
        var connection = await NewDatabaseAsync();
        var crashing = new PostgresPublishLeaseProvider(connection);
        var survivor = new PostgresPublishLeaseProvider(connection);
        var subject = Guid.NewGuid();
        var held = await crashing.TryAcquireAsync(subject, CancellationToken.None);
        Assert.IsNotNull(held);
        Assert.IsNull(await survivor.TryAcquireAsync(subject, CancellationToken.None));

        // The holder's process is gone: its database session ends without anything being disposed.
        await using (var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString))
        {
            await admin.OpenAsync();
            await using var kill = new NpgsqlCommand(
                // pg_locks spans the whole server, and other tests run against it at the same time: only this database's lease key
                // (a single bigint key has objsubid 1) may be touched, never another test's catalog locks.
                "SELECT pg_terminate_backend(pid) FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 1 " +
                "AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND pid <> pg_backend_pid()", admin);
            await kill.ExecuteNonQueryAsync();
        }

        IAsyncDisposable? taken = null;
        for (var attempt = 0; attempt < 50 && taken is null; attempt++)
        {
            taken = await survivor.TryAcquireAsync(subject, CancellationToken.None);
            if (taken is null)
            {
                await Task.Delay(100);
            }
        }

        Assert.IsNotNull(taken, "A lease nobody can still be holding is free, which is what proves an \"uploading\" row abandoned.");
        await taken.DisposeAsync();
        await held.DisposeAsync();
    }
}
