using FamilyLibrarian.Application.Conversation;

namespace FamilyLibrarian.Infrastructure.Persistence;

public sealed class EfUnitOfWork(AppDbContext database) : IConversationTransaction
{
    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);

        // Join a transaction the caller already opened (the request repository does the same).
        if (database.Database.CurrentTransaction is not null)
        {
            return await operation(cancellationToken);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var result = await operation(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            // Nothing written inside survives; also drop what the context still thinks is pending.
            database.ChangeTracker.Clear();
            throw;
        }
    }
}
