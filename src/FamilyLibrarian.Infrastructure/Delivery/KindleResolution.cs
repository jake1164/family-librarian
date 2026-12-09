using System.Linq.Expressions;
using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Infrastructure.Delivery;

/// <summary>
/// Which Kindle attempts are finished for the Publishing activity page. One definition, used by the current-work query and the
/// history query alike, so every delivery is in exactly one of them and none can fall between.
/// </summary>
/// <remarks>
/// A delivery is finished when its latest attempt was received, was accepted by CWA and nobody has reported it missing, or was
/// cancelled. Everything else (waiting, sending, failed, an unknown outcome, reported missing) needs a person or is still moving,
/// unless its Kindle has since been deleted: nothing can be sent there again, so a settled attempt is finished too.
/// </remarks>
internal static class KindleResolution
{
    public static Expression<Func<DeliveryAttempt, bool>> IsResolved(IQueryable<DeliveryTarget> targets) => attempt =>
        attempt.Status == DeliveryAttemptStatus.Cancelled ||
        (attempt.Status == DeliveryAttemptStatus.Submitted &&
         attempt.ConfirmationStatus != DeliveryConfirmationStatus.ReportedMissing) ||
        (attempt.Status != DeliveryAttemptStatus.Pending && attempt.Status != DeliveryAttemptStatus.Submitting &&
         targets.Any(target => target.Id == attempt.DeliveryTargetId && target.DeletedAtUtc != null));

    public static Expression<Func<DeliveryAttempt, bool>> IsUnresolved(IQueryable<DeliveryTarget> targets)
    {
        // The exact negation of IsResolved, so no delivery can be in both lists or neither.
        var resolved = IsResolved(targets);
        return Expression.Lambda<Func<DeliveryAttempt, bool>>(Expression.Not(resolved.Body), resolved.Parameters);
    }
}
