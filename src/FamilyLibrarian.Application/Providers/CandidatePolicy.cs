using FamilyLibrarian.Application.Catalog;

namespace FamilyLibrarian.Application.Providers;

/// <summary>
/// Whether a source has said a candidate may not be acquired at all. This is the source's own policy decision
/// (<c>availability: blocked</c> at search time, or the synchronous <c>403 POLICY_BLOCKED</c> refusal of the same
/// copy), and approval cannot clear it. Nothing automatic or requester-driven may act on it.
/// </summary>
internal static class CandidatePolicy
{
    private const int MaxReasonLength = 240;

    /// <summary>
    /// The provider's own error code for that refusal, kept on a settled local intent so it reads as a policy decision
    /// rather than a download failure.
    /// </summary>
    internal const string ErrorCode = "POLICY_BLOCKED";

    /// <summary>
    /// How long before the same provider is asked about the same format again after its policy refused a copy. A refusal
    /// is not a failed lookup to retry at once, and the candidate is already known to be blocked; the next scheduled
    /// check or another source is soon enough.
    /// </summary>
    internal static readonly TimeSpan RetryCooldown = TimeSpan.FromDays(1);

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
        return BlockedMessage(option.AcquisitionTerms?.Reason);
    }

    /// <summary>
    /// The same explanation from the source's reason alone, so a block found at search time and the refusal of that same
    /// copy at submission time read alike. The reason is the source's own text: bounded, never trusted for anything but
    /// display.
    /// </summary>
    internal static string BlockedMessage(string? reason)
    {
        reason = reason?.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(reason))
        {
            return "This source's policy does not allow this copy to be acquired, so it was not requested.";
        }

        reason = reason.Length <= MaxReasonLength ? reason : reason[..MaxReasonLength];
        return $"This source's policy does not allow this copy to be acquired: {reason}. It was not requested.";
    }
}
