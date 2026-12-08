using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Which of a provider's choices an administrator may be offered, given the terms the job reports (docs/04 §8c). Every
/// rule only takes choices away. The same result is shown and accepted, so a choice not offered cannot be sent.
/// </summary>
public static class ProviderApprovalTerms
{
    /// <returns>
    /// The offer with only its usable choices, and whether a counted choice was withheld for lacking a ceiling.
    /// </returns>
    public static (ProviderApprovalOffer? Offer, bool CeilingMissing) Usable(
        ProviderApprovalOffer? offer, ProviderAuthorization? authorization)
    {
        if (offer is null)
        {
            return (null, false);
        }

        var ceilingMissing = false;
        // An unreadable profile may be a persistent one, so it gets the persistent restrictions and none of its permissions.
        var restricted = authorization is { Profile: not ProviderApprovalProfile.Finite };
        var granted = authorization?.State is ProviderAuthorizationState.Active or ProviderAuthorizationState.Uncertain
            or ProviderAuthorizationState.Submitted;
        var actions = offer.Actions.Where(action =>
        {
            if (action.Acknowledges is { } code)
            {
                // One fact, for one current hold, on an approval that is persistent and has not been handed on.
                return !action.AllowsCost && action.Acknowledgement is not null &&
                    authorization is
                    {
                        Profile: ProviderApprovalProfile.Persistent,
                        State: ProviderAuthorizationState.Active,
                        Hold: { Automatic: false } hold
                    } &&
                    string.Equals(hold.Code, code, StringComparison.Ordinal);
            }

            if (!restricted)
            {
                return true;
            }

            // An approval already given keeps its terms: nothing here replaces it.
            if (granted)
            {
                return false;
            }

            if (action.AllowsCost && action.MaxCostBytes is null)
            {
                ceilingMissing = true;
                return false;
            }

            return true;
        }).ToArray();

        return (offer with { Actions = actions }, ceilingMissing);
    }

    /// <summary>What a report says is keeping an active approval from proceeding.</summary>
    public static ProviderJobApprovalHold HoldKind(ProviderAuthorization? authorization) =>
        authorization is not { State: ProviderAuthorizationState.Active, Hold: { } hold }
            ? ProviderJobApprovalHold.None
            : hold is { Code: not null, Automatic: true }
                ? ProviderJobApprovalHold.Automatic
                : ProviderJobApprovalHold.ActionNeeded;
}
