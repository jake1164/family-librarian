using FamilyLibrarian.Application.Catalog;

namespace FamilyLibrarian.Application.Providers;

/// <summary>
/// Whether a source has said a candidate may not be acquired at all. This is the source's own policy decision
/// (<c>availability: blocked</c>); approval cannot clear it, and nothing automatic or requester-driven may act on it.
/// </summary>
internal static class CandidatePolicy
{
    private const int MaxReasonLength = 240;

    /// <summary>True only for an explicit <c>blocked</c>; a missing or unknown availability is never a block here.</summary>
    internal static bool IsBlocked(FulfillmentOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return option.AcquisitionTerms?.Availability == ProviderCandidateAvailability.Blocked;
    }

    /// <summary>The administrator-facing explanation for a blocked candidate, using the source's reason when it gave one.</summary>
    internal static string BlockedMessage(FulfillmentOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var reason = option.AcquisitionTerms?.Reason?.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(reason))
        {
            return "This source's policy does not allow this copy to be acquired, so it was not requested.";
        }

        // The reason is the source's own text: bounded, never trusted for anything but display.
        reason = reason.Length <= MaxReasonLength ? reason : reason[..MaxReasonLength];
        return $"This source's policy does not allow this copy to be acquired: {reason}. It was not requested.";
    }
}
