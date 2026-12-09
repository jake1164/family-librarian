using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Application.Delivery;

public interface IDeliveryTargetRepository
{
    Task<DeliveryTarget?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The user's targets that have not been deleted, oldest first.</summary>
    Task<IReadOnlyList<DeliveryTarget>> ListForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Includes deleted targets, only for naming the Kindle a past delivery went to.</summary>
    Task<IReadOnlyList<DeliveryTarget>> ListForUserWithDeletedAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Every delivery target that has not been deleted -- the admin accounts page's Kindle list.</summary>
    Task<IReadOnlyList<DeliveryTarget>> ListAllAsync(CancellationToken cancellationToken);

    void Add(DeliveryTarget target);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
