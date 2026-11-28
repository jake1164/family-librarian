using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Admission;

/// <summary>The allowance that applies to one account, and whether each part is its own or the default.</summary>
public sealed record EffectiveAllowance(
    AcquisitionQuota Quota, bool QuotaInherited, CapacityLimit Outstanding, bool OutstandingInherited)
{
    /// <summary>
    /// The one place an account's allowance is resolved: its own value, else the system default. Each part resolves on its
    /// own. A future account-type default belongs between the two, here and nowhere else. System-wide limits are not part
    /// of this: they always apply as well, to every account including administrators.
    /// </summary>
    public static EffectiveAllowance Resolve(AcquisitionLimitValues defaults, UserAcquisitionAllowance? own)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        return new EffectiveAllowance(
            own?.Quota ?? defaults.UserQuota, own?.Quota is null,
            own?.Outstanding ?? defaults.UserOutstanding, own?.Outstanding is null);
    }
}
