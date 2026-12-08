using System.Linq.Expressions;
using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Infrastructure.Delivery;

/// <summary>
/// Which Kindle attempts are finished for the Publishing activity page. One definition, used by the current-work query and the
/// history query alike, so every delivery is in exactly one of them and none can fall between.
/// </summary>
/// <remarks>
/// A delivery is finished when its latest attempt was received, was accepted by CWA and nobody has reported it missing, or was
/// cancelled. Everything else (waiting, sending, failed, an unknown outcome, reported missing) needs a person or is still moving.
/// </remarks>
internal static class KindleResolution
{
    public static readonly Expression<Func<DeliveryAttempt, bool>> IsResolved = attempt =>
        attempt.Status == DeliveryAttemptStatus.Cancelled ||
        (attempt.Status == DeliveryAttemptStatus.Submitted &&
         attempt.ConfirmationStatus != DeliveryConfirmationStatus.ReportedMissing);

    public static readonly Expression<Func<DeliveryAttempt, bool>> IsUnresolved = attempt =>
        attempt.Status != DeliveryAttemptStatus.Cancelled &&
        (attempt.Status != DeliveryAttemptStatus.Submitted ||
         attempt.ConfirmationStatus == DeliveryConfirmationStatus.ReportedMissing);
}
