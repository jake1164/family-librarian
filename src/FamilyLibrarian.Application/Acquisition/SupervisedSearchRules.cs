using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// The two rules of a supervised search that the request pages need to agree with the search itself: which sources
/// may be searched this way, and which request cycle a stored answer belongs to.
/// </summary>
public static class SupervisedSearchRules
{
    /// <summary>A source that is switched on, is allowed fallback searches, and declares that it can do them.</summary>
    public static bool IsSearchable(ExternalProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.IsEnabled && provider.FallbackSearchEnabled && ProviderInteractionFeatures.SupportsFallbackSearch(provider);
    }

    /// <summary>
    /// When the request last entered the acquisition queue from outside it: when it was made, or asked for again after
    /// being cancelled or closed. Coming back from a review is not a new cycle.
    /// </summary>
    public static DateTimeOffset CycleStartedAtUtc(
        DateTimeOffset requestedAtUtc, IEnumerable<(RequestStatus? From, RequestStatus To, DateTimeOffset AtUtc)> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history
            .Where(entry => entry.To == RequestStatus.PendingAcquisition &&
                entry.From is not (RequestStatus.NeedsReview or RequestStatus.PendingAcquisition))
            .Select(entry => (DateTimeOffset?)entry.AtUtc)
            .Max() ?? requestedAtUtc;
    }
}
