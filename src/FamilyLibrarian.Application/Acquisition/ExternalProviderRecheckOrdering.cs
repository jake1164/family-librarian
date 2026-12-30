using System.Runtime.ExceptionServices;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

public sealed partial class ExternalProviderRecheckService
{
    /// <summary>
    /// Whether this source's check of the format is due: on its schedule, or because the restricted-copy hold that
    /// deferred its last copy has ended. A request waiting on a person is only rechecked in the cases described below.
    /// </summary>
    private async Task<bool> IsCheckDueAsync(
        BookRequest request, RequestFormat format, ExternalProvider provider, WorkSummary? work, ProviderAttempt? latest,
        CancellationToken cancellationToken)
    {
        // The hold's own marker makes only what it deferred due; every other lookup keeps its schedule.
        if (!IsDue(latest, request, clock.UtcNow) &&
            !(restrictedGate is not null && await restrictedGate.HoldHasEndedAsync(request, format, latest, cancellationToken)))
        {
            return false;
        }

        // A review that is not a preference question is rechecked only once the attempt budget is spent: that is the
        // request left waiting for a better copy. Any other NeedsReview request belongs to a librarian.
        var parkedReview = request.Status == RequestStatus.NeedsReview &&
            request.ReviewCategory != RequestReviewCategory.PreferenceAmbiguity && !request.RequiresManualFulfillment;
        return !(request.Status == RequestStatus.NeedsReview &&
            request.ReviewCategory != RequestReviewCategory.PreferenceAmbiguity &&
            request.CountAutomaticCandidateFailures(format.Id, provider.ProviderId) < provider.AutomaticAttemptLimit &&
            !parkedReview &&
            (questions is null || work is null || await questions.FindReserveAsync(request, format, work.Title, cancellationToken) is null));
    }

    /// <summary>
    /// Puts first the source holding the best copy among every source due now. Each due source is searched up front (the
    /// searches are then consumed by the normal loop, so nothing is searched twice) and judged by the rules the loop itself
    /// applies: the source's confidence level decides what is eligible, and the shared ranking decides which is best.
    /// Without this the first source that started a download won simply by being first. A source that cannot be searched
    /// keeps its failure for the loop to record when its turn comes.
    /// </summary>
    private async Task<IReadOnlyList<ExternalProvider>> OrderByBestCopyAsync(
        BookRequest request, RequestFormat format, WorkSummary? work, ExternalProvider[] scheduled,
        Dictionary<string, PreparedSearch> prepared, CancellationToken searchDeadline, CancellationToken cancellationToken)
    {
        if (work is null)
        {
            return scheduled;
        }

        var due = new List<(ExternalProvider Provider, ProviderAttempt? Latest)>();
        foreach (var provider in scheduled)
        {
            var latest = await attempts.FindLatestForFormatAsync(format.Id, provider.ProviderId, cancellationToken);
            // A source known to be unavailable is recorded by the loop without a search; it cannot offer a copy.
            if (!ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(provider) &&
                !ExternalCandidateAvailabilityChecker.IsKnownAcquireUnavailable(provider) &&
                await IsCheckDueAsync(request, format, provider, work, latest, cancellationToken))
            {
                due.Add((provider, latest));
            }
        }

        var identity = new BookIdentity(
            work.Title, work.PrimaryAuthor, work.Isbn13s, work.Authors, work.Series, work.Language, work.PublicationYear,
            work.Publisher, work.AlternateTitles, work.SameLanguageTitles);
        foreach (var (provider, latest) in due.Where(item => !prepared.ContainsKey(item.Provider.ProviderId)))
        {
            var retry = latest?.Outcome == ProviderAttemptOutcome.Retrying;
            var cycleStart = DateTimeOffset.MinValue;
            if (retry)
            {
                cycleStart = (await attempts.ListForRequestAsync(request.Id, cancellationToken))
                    .Where(attempt => attempt.RequestFormatId == format.Id &&
                        string.Equals(attempt.ProviderId, provider.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                        attempt.Outcome != ProviderAttemptOutcome.Retrying)
                    .Select(attempt => attempt.AttemptedAtUtc)
                    .OrderDescending().Skip(1)
                    .DefaultIfEmpty(DateTimeOffset.MinValue).First();
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(searchDeadline);
            var startedAt = clock.UtcNow;
            try
            {
                var exclusions = ExternalCandidateExclusions.From(request.DeclinedCandidates, provider.ProviderId, format.Id);
                prepared[provider.ProviderId] = new(
                    await SearchPooledAsync(provider, identity, format.MediaType, exclusions, limit, format.Id, retry, cycleStart, cancellationToken),
                    StartedAtUtc: startedAt);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Whatever went wrong surfaces, exactly as it always did, when the loop reaches this source.
                prepared[provider.ProviderId] = new(null, ExceptionDispatchInfo.Capture(exception), limit.IsCancellationRequested);
            }
        }

        var best = new List<(FulfillmentOption Option, ExternalProvider Provider)>();
        foreach (var (provider, _) in due)
        {
            if (!prepared.TryGetValue(provider.ProviderId, out var search) || search.Search is null)
            {
                continue;
            }

            var exclusions = ExternalCandidateExclusions.From(request.DeclinedCandidates, provider.ProviderId, format.Id);
            var options = search.Search.AutomaticChoices.Where(option => !exclusions.Excludes(option) &&
                IsUsableContainer(format, option)).ToArray();
            var (matches, parts) = FindEligibleCopies(
                format, provider, identity, exclusions, search.Search, CollapseEquivalentReviewOptions(options),
                ReviewableForRequester(options, work.Language));
            var winner = parts?.Parts[0] ?? matches.FirstOrDefault();
            if (parts is null && format.MediaType == RequestMediaType.Audiobook && matches.Length > 0)
            {
                var preference = await GetNarrationPreferenceAsync(request.UserId, cancellationToken);
                winner = AudiobookCandidateSelector.Select(matches, preference).Winner;
            }

            if (winner is not null)
            {
                best.Add((winner, provider));
            }
        }

        if (best.Count == 0)
        {
            return scheduled;
        }

        var ranked = CandidateConfidence.Rank(best.Select(item => item.Option), format.MediaType)
            .Select(option => best.First(item => ReferenceEquals(item.Option, option)).Provider)
            .ToArray();
        return [.. ranked, .. scheduled.Where(provider => !ranked.Contains(provider))];
    }

    private bool IsUsableContainer(RequestFormat format, FulfillmentOption option) =>
        format.MediaType != RequestMediaType.Audiobook ||
        string.IsNullOrWhiteSpace(option.Format) ||
        AudiobookFormatPolicy.IsUsableForAutomaticAcquisition(option.Format) && IsImportableAudiobookFormat(option.Format);

    private (FulfillmentOption[] Matches, AudiobookPartSetSelection? Parts) FindEligibleCopies(
        RequestFormat format, ExternalProvider provider, BookIdentity identity, ExternalCandidateExclusions exclusions,
        PooledSearch search, IReadOnlyList<FulfillmentOption> reviewable, IReadOnlyList<FulfillmentOption> sameWorkPool)
    {
        var level = provider.EffectiveConfidence(format.MediaType);
        var matches = CandidateConfidence.Rank(reviewable.Where(option => !exclusions.Excludes(option) &&
            CandidateConfidence.Allows(level, CandidateConfidence.Classify(option))), format.MediaType).ToArray();
        if (matches.Length == 0 &&
            SameWorkCandidateSelector.TrySelect(sameWorkPool, identity, format.MediaType, level) is { } sameWork &&
            CandidateConfidence.Allows(level, sameWork.Tier))
        {
            matches = [sameWork.Winner];
        }

        var completeSet = format.MediaType == RequestMediaType.Audiobook && level != ProviderConfidenceLevel.SuggestOnly && partSets is not null
            ? AudiobookPartSetSelector.TrySelect(reviewable.Where(option => search.VariantOf(option).IsBase), level)
            : null;
        return (matches, completeSet);
    }
}
