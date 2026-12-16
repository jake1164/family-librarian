namespace FamilyLibrarian.Application.Abstractions;

/// <summary>
/// Runs several saves as one. Failure rolls back every write made inside, and entities loaded before it must be read
/// again. Keep calls to other services outside: they cannot be rolled back.
/// </summary>
public interface IUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
}
