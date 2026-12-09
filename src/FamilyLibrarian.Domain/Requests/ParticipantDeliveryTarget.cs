namespace FamilyLibrarian.Domain.Requests;

/// <summary>One Kindle a participant asked to receive a shared request's ebook on.</summary>
public sealed class ParticipantDeliveryTarget
{
    private ParticipantDeliveryTarget() { }

    internal ParticipantDeliveryTarget(Guid requestId, Guid userId, Guid deliveryTargetId)
    {
        RequestId = requestId;
        UserId = userId;
        DeliveryTargetId = deliveryTargetId;
    }

    public Guid RequestId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid DeliveryTargetId { get; private set; }
}
