using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Admission;

/// <summary>
/// Decides when a requested format is only waiting for a source to exist, which releases its outstanding capacity. It is
/// deliberately strict: anything that is not proof of "every source was searched completely and had nothing" leaves the
/// format counted. The classification stays until a source is found, something fails, or the request changes; a later
/// recheck that errors proves nothing new either way.
/// </summary>
public sealed class SourceAvailabilityService(
    IRequestRepository requests,
    IProviderAttemptRepository attempts,
    IProviderAcquisitionJobStore jobs,
    IEnumerable<IAutomaticDirectAcquisitionProvider> builtInProviders,
    IExternalProviderStore externalProviders,
    IAcquisitionLimitStore store,
    IClock clock)
{
    /// <summary>
    /// Classifies <paramref name="format"/> if the evidence allows it. The caller must have saved this pass's lookups first.
    /// </summary>
    public async Task ReconcileAsync(BookRequest request, RequestFormat format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(format);

        if (request.RequiresManualFulfillment ||
            format.Status != RequestFormatStatus.Requested ||
            format.AwaitingSourceSinceUtc is not null ||
            format.AcquisitionFailedAtUtc is not null ||
            request.QuestionFormatId == format.Id ||
            request.ReviewCandidates.Any(candidate => candidate.RequestFormatId == format.Id))
        {
            return;
        }

        // A review other than another format's preference question means something here needs a librarian.
        if (request.Status != RequestStatus.PendingAcquisition &&
            !(request.Status == RequestStatus.NeedsReview && request.ReviewCategory == RequestReviewCategory.PreferenceAmbiguity))
        {
            return;
        }

        if (await requests.HasAcquiredArtifactAsync(format.Id, cancellationToken) ||
            (await jobs.ListActiveForFormatAsync(format.Id, cancellationToken)).Count > 0 ||
            await store.HasUnresolvedHeldFileAsync(format.Id, cancellationToken))
        {
            return;
        }

        var sources = new List<string>();
        foreach (var provider in builtInProviders)
        {
            // Enabled but not ready (a catalogue still importing) is a source that has not answered yet.
            if (await provider.IsSearchSourceAsync(format.MediaType, cancellationToken))
            {
                sources.Add(provider.Id);
            }
        }

        sources.AddRange((await externalProviders.ListEnabledAsync(cancellationToken))
            .Where(provider => provider.RecheckSchedule is ProviderRecheckSchedule.Daily or ProviderRecheckSchedule.Weekly)
            .Select(provider => provider.ProviderId));
        if (sources.Count == 0)
        {
            return;
        }

        foreach (var source in sources)
        {
            var latest = await attempts.FindLatestForFormatAsync(format.Id, source, cancellationToken);
            if (latest is not { FoundNoEligibleSource: true } || latest.AttemptedAtUtc < request.StatusChangedAtUtc)
            {
                return;
            }
        }

        format.MarkAwaitingSource(clock.UtcNow);
        await requests.SaveChangesAsync(cancellationToken);
    }
}
