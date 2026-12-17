using FamilyLibrarian.Application.Accounts;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.DecisionCapture;
using FamilyLibrarian.Domain.DecisionCapture;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Accounts;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Moves a request through unattended acquisition whenever an explicitly
/// opt-in provider returns one high-confidence direct-download match — and
/// keeps retrying on its own, once the cooldown elapses, for as long as none
/// has found anything yet.
/// </summary>
/// <remarks>
/// This service intentionally cannot use store offers, external actions, or
/// admin-registered external providers. Those options may be useful to show a
/// librarian, but do not carry the provider-specific confidence guarantee this
/// workflow requires. Every acquired file still enters quarantine, is scanned,
/// structurally validated, identity-checked, and only then sent to its library.
/// <para>
/// A request only ever reaches <see cref="RequestStatus.NeedsReview"/> from
/// here for the two cases that genuinely need a librarian's judgment:
/// different providers confidently disagreeing on which file is the right
/// one, or a downloaded file failing its post-download security/identity
/// check. Coming up empty is not one of those — that just means "not yet",
/// so the request stays in the automatic queue and tries again later.
/// </para>
/// </remarks>
/// <summary>Outcome of resolving a SELFSERV-1 <see cref="RequestReviewCategory.PreferenceAmbiguity"/> review.</summary>
public enum PreferenceAmbiguityResolutionOutcome
{
    Resolved,
    NotFound,
    Unauthenticated,
    Conflict,
    NotAsked,
    InvalidPreference,
    LibrarianReviewRequired,

    /// <summary>The queue is paused or every workflow slot is busy. Nothing changed and the question is still open.</summary>
    Deferred,

    /// <summary>Another copy of the format is approved for download. Nothing changed and the question is still open.</summary>
    Held
}

/// <summary>What happened to the retry budget when an automatic provider job failed.</summary>
public sealed record ExternalFailureOutcome(bool AdvancesToNextCandidate, int FailuresSoFar, int AttemptLimit);

public sealed class AutomaticRequestFulfillmentService(
    IRequestRepository requests,
    IProviderAttemptRepository attempts,
    IEnumerable<IAutomaticDirectAcquisitionProvider> providers,
    DirectAcquisitionSecurityService acquisition,
    IClock clock,
    NotificationService notifications,
    ICurrentUser currentUser,
    IUserAccountStore accounts,
    AcquisitionWorkflowGate workflows,
    AcquisitionAdmissionService admission,
    SourceAvailabilityService availability,
    IProviderAcquisitionJobStore providerJobs,
    AcquisitionQuestionService? questions = null,
    AcquisitionPreferenceService? preferences = null,
    IDecisionOutcomeRecorder? outcomes = null,
    RestrictedCopyGate? restrictedGate = null) : IPartSetReviewRouter
{
    private const int BatchSize = 20;

    /// <summary>
    /// Sends a request to a librarian outright, for a failure that must not be
    /// retried automatically (an audiobook set that could not be completed).
    /// </summary>
    public async Task SendToReviewAsync(Guid requestId, string reason, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return;
        }

        await MarkForReviewAsync(request, RequestReviewCategory.SecurityOrIdentityFailure, reason, cancellationToken);
        await requests.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Completes the existing review flow when an automatic provider job fails
    /// after submit -- but first rules the failed candidate out so the next
    /// scheduled pass can advance to the next ranked one (PROVIDER-7).
    /// </summary>
    /// <returns>
    /// Whether the provider's attempt budget still had room, meaning the
    /// request was left in the automatic queue to try the next candidate
    /// rather than moved to review, plus the counts the ledger needs to say
    /// "attempt 2 of 3". The caller uses the first to schedule a prompt
    /// recheck: the next attempt is a different record, not a repeat of the
    /// lookup that just failed.
    /// </returns>
    public async Task<ExternalFailureOutcome> RecordExternalAcquisitionFailureAsync(
        Guid requestId, Guid requestFormatId, string providerId, string candidateReference,
        string? candidateFingerprint, int automaticAttemptLimit, string reason, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
            return new ExternalFailureOutcome(false, 0, automaticAttemptLimit);

        request.Formats.FirstOrDefault(format => format.Id == requestFormatId)?.MarkAcquisitionFailed(clock.UtcNow);
        var failures = 0;
        if (!string.IsNullOrWhiteSpace(providerId) && !string.IsNullOrWhiteSpace(candidateReference))
        {
            request.RecordAutomaticCandidateFailure(
                requestFormatId, providerId, candidateReference, reason, clock.UtcNow, candidateFingerprint);
            failures = request.CountAutomaticCandidateFailures(requestFormatId, providerId);
            // The downloaded copy failed its post-download check. Fixed fact only: the free-text reason is never recorded.
            await outcomes.ReportAsync(DecisionOutcomeKind.VerificationFailed, "automatic-verification", DecisionOutcomeStrength.Strong,
                DecisionOutcomeTarget.Candidate(requestId, providerId, candidateReference), cancellationToken);

            if (failures < automaticAttemptLimit)
            {
                // One bad copy is not a reason to stop. Leave the request in
                // the automatic queue with this candidate ruled out.
                await requests.SaveChangesAsync(cancellationToken);
                return new ExternalFailureOutcome(true, failures, automaticAttemptLimit);
            }
        }

        await MarkForReviewAsync(request, RequestReviewCategory.SecurityOrIdentityFailure, reason, cancellationToken);
        await requests.SaveChangesAsync(cancellationToken);
        return new ExternalFailureOutcome(false, failures, automaticAttemptLimit);
    }

    /// <summary>
    /// An automatically fetched copy passed every check. If its request was waiting in review (parked on a held copy, or past its
    /// attempt budget) the review is moot: it is withdrawn and administrators are told. The held copy is removed by clean-up.
    /// </summary>
    public async Task RecordExternalAcquisitionSuccessAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null || !request.WithdrawReviewForSuccessfulAttempt("A newer copy passed its checks.", clock.UtcNow))
        {
            return;
        }

        await requests.SaveChangesAsync(cancellationToken);
        var view = await requests.FindAdminViewAsync(request.Id, cancellationToken);
        await notifications.RecordBetterCopyFoundAsync(request.Id, view?.Request.WorkTitle ?? "a book", cancellationToken);
    }

    /// <summary>
    /// How long to wait before asking the same provider about the same format
    /// again after it found nothing. A free catalog's contents change slowly,
    /// so this trades a little latency for not hammering an unauthenticated
    /// API every poll cycle for a book it has already said it doesn't have.
    /// </summary>
    private static readonly TimeSpan RetryCooldown = TimeSpan.FromDays(1);

    public Task<int> ProcessPendingAsync(CancellationToken cancellationToken) =>
        ProcessPendingAsync(null, cancellationToken);

    public async Task<(int Acquired, int Checked)> ProcessSourceRoundAsync(
        ExternalProviderRecheckService external, CancellationToken cancellationToken)
    {
        var round = new SourceRound(this);
        var checkedProviders = await external.ProcessDueAsync(round, cancellationToken);
        var acquired = await ProcessPendingAsync(round, cancellationToken);
        return (acquired, checkedProviders);
    }

    private async Task<int> ProcessPendingAsync(SourceRound? round, CancellationToken cancellationToken)
    {
        var automaticProviders = providers.ToArray();
        if (automaticProviders.Length == 0)
        {
            return 0;
        }

        // Paused, or every slot busy: queued requests simply wait. Nothing is searched, so nothing is recorded or retried.
        if (!await workflows.CanStartAnyAsync(cancellationToken))
        {
            return 0;
        }

        // Least recently looked at first, so requests that are waiting cannot keep newer ones out of the batch for good.
        var pending = await requests.ListPendingForAutomaticFulfillmentAsync(
            BatchSize, cancellationToken, includeNeedsReview: true, orderByLeastRecentlyAttempted: true,
            excludedFormatIds: await admission.ListCapacityDeferredFormatIdsAsync(cancellationToken));
        var processed = 0;

        foreach (var request in pending)
        {
            if (request.RequiresManualFulfillment) continue;
            var refreshLegacyReview = IsLegacyCollapsedPreferenceReview(request);
            var reviewedFormatIds = request.Status == RequestStatus.NeedsReview && !refreshLegacyReview
                ? request.ReviewCandidates.Select(candidate => candidate.RequestFormatId).ToHashSet()
                : [];
            foreach (var format in request.Formats.Where(format =>
                format.Status == RequestFormatStatus.Requested && !reviewedFormatIds.Contains(format.Id)))
            {
                if ((round is { HasExternalSources: true } && !round.BuiltInLookups.ContainsKey(format.Id)) ||
                    await requests.HasAcquiredArtifactAsync(format.Id, cancellationToken) ||
                    await requests.HasDownloadInProgressAsync(format.Id, cancellationToken) ||
                    await ProviderFormatHolds.IsHeldAsync(providerJobs, format.Id, clock.UtcNow, cancellationToken))
                {
                    continue;
                }

                // A format waiting for a source is not even searched while it could not take a place back.
                if (!await admission.HasRoomToResumeAsync(format, cancellationToken))
                {
                    continue;
                }

                using var slot = await workflows.TryStartAsync(format.Id, cancellationToken);
                if (!slot.Granted)
                {
                    continue;
                }

                using var decisionDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                decisionDeadline.CancelAfter(SourceSearchDecisionDeadline);
                var lookups = round is not null && round.BuiltInLookups.TryGetValue(format.Id, out var searched)
                    ? searched
                    : await SearchBuiltInAsync(request, format, refreshLegacyReview, decisionDeadline.Token, cancellationToken);
                var options = lookups.SelectMany(lookup => lookup.Found);

                // A previously-declined candidate ("keep looking") must not
                // come back on the very next pass just because the retry cooldown
                // was bypassed by the dismissal itself -- only a genuinely
                // different provider result is offered again.
                var declined = request.DeclinedCandidates
                    .Where(candidate => candidate.RequestFormatId == format.Id)
                    .Select(candidate => (candidate.ProviderId, candidate.ProviderResultId))
                    .ToHashSet(StringTupleComparer.OrdinalIgnoreCase);

                var distinctOptions = options
                    .GroupBy(option => (option.ProviderId, option.ProviderResultId), StringTupleComparer.OrdinalIgnoreCase)
                    .Select(group => group.Single())
                    .Where(option => !declined.Contains((option.ProviderId, option.ProviderResultId)))
                    .ToArray();

                // A RequiresLanguageConfirmation option (ACCURACY-1: title/author
                // matched, but every result was excluded by LanguageAcceptance)
                // must never be auto-selected here -- it is kept separate so it
                // can be offered to the requester as a preference decision below
                // instead of silently acquired or silently discarded.
                var automaticFormatOptions = format.MediaType == RequestMediaType.Audiobook
                    ? distinctOptions.Where(option => AudiobookFormatPolicy.IsUsableForAutomaticAcquisition(option.Format)).ToArray()
                    : distinctOptions;
                // A source turned up for a format that was waiting for one: it takes its place back before anything is
                // fetched or asked. With no room, nothing is recorded and it is looked at again once there is.
                // The "ask me when a restricted copy exists" rule applies to these sources too. They were searched; only
                // the download waits. Waiting for the restricted answer records nothing; a hold records the lookups, so
                // they are not repeated within their cooldown, and letting the ordinary copy proceed overrides that.
                if (automaticFormatOptions.Length > 0 && restrictedGate is not null)
                {
                    var restricted = await restrictedGate.EvaluateAsync(request, format, cancellationToken);
                    if (restricted == RestrictedCopyGateDecision.WaitForSearch)
                    {
                        continue;
                    }

                    if (restricted == RestrictedCopyGateDecision.HoldForAdministrator)
                    {
                        // Only a lookup that found a copy was deferred by the hold; an empty or failed one keeps its own
                        // schedule, so ending the hold never makes unrelated retries due.
                        foreach (var (heldAttempt, _) in lookups)
                        {
                            attempts.Add(heldAttempt.Outcome == ProviderAttemptOutcome.CandidatesFound
                                ? heldAttempt.AsHeldForRestrictedCopy()
                                : heldAttempt);
                        }

                        continue;
                    }
                }

                if (automaticFormatOptions.Length > 0 && !await admission.TryResumeAsync(format, cancellationToken))
                {
                    continue;
                }

                foreach (var (attempt, found) in lookups)
                {
                    var nothingEligible = attempt.Outcome != ProviderAttemptOutcome.Failed && !found.Any(option =>
                        !declined.Contains((option.ProviderId, option.ProviderResultId)) &&
                        (format.MediaType != RequestMediaType.Audiobook ||
                            AudiobookFormatPolicy.IsUsableForAutomaticAcquisition(option.Format)));
                    attempts.Add(nothingEligible ? attempt.AsConclusivelyEmpty() : attempt);
                }

                var autoEligible = automaticFormatOptions.Where(option => !option.RequiresLanguageConfirmation).ToArray();
                var languageExcluded = automaticFormatOptions.Where(option => option.RequiresLanguageConfirmation).ToArray();

                // Cross-record audiobook selection -- narration preference,
                // completeness, then packaging/popularity/ID as late
                // tiebreakers -- resolves only same-source candidates.
                // Different sources remain a real trust disagreement (below).
                // Multiple acceptable candidates never force a review by
                // themselves: AudiobookCandidateSelector's comparator chain
                // always ends in a stable-ID tiebreak, so it always produces
                // exactly one winner from an acceptable candidate set. The
                // one exception is genuine unresolved uncertainty -- a
                // HumanOnly requirement no candidate can confirm satisfying.
                if (format.MediaType == RequestMediaType.Audiobook &&
                    autoEligible.Length > 0 &&
                    autoEligible.Select(option => option.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                {
                    var preference = await GetNarrationPreferenceAsync(request.UserId, cancellationToken);
                    var selection = AudiobookCandidateSelector.Select(autoEligible, preference);
                    if (selection.Winner is { } winner)
                    {
                        autoEligible = [winner with { AutomaticSelectionReason = selection.DecisionReason }];
                    }
                    else if (selection.CandidatesRequiringNarrationConfirmation.Count > 0)
                    {
                        await MarkForReviewAsync(
                            request, RequestReviewCategory.PreferenceAmbiguity,
                            selection.DecisionReason, cancellationToken,
                            selection.CandidatesRequiringNarrationConfirmation.Select(option =>
                                RequestReviewCandidateRecord.From(format.Id, option))
                                .ToArray());
                        await attempts.SaveChangesAsync(cancellationToken);
                        await requests.SaveChangesAsync(cancellationToken);
                        continue;
                    }
                    else
                    {
                        autoEligible = [];
                    }
                }

                if (autoEligible.Length > 1)
                {
                    if (autoEligible.Select(option => option.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                    {
                        // One provider found multiple plausible editions of the
                        // same work -- per SELFSERV-1, an edition preference is
                        // the requester's call, not a trust/safety concern, so
                        // this is routed the same way as a language-excluded
                        // result rather than the cross-provider case below.
                        await MarkForReviewAsync(
                            request, RequestReviewCategory.PreferenceAmbiguity,
                            DescribeSameProviderAmbiguity(autoEligible), cancellationToken,
                            autoEligible.Select(option =>
                                RequestReviewCandidateRecord.From(format.Id, option))
                                .ToArray());
                        await attempts.SaveChangesAsync(cancellationToken);
                        await requests.SaveChangesAsync(cancellationToken);
                        // A request can ask for both ebook and audiobook. An
                        // ambiguity in one format must not prevent a separate
                        // requested format with one safe candidate from being
                        // acquired in this same pass.
                        continue;
                    }

                    // Different providers confidently disagree on the file. Picking
                    // one automatically risks shipping the wrong edition, so this is
                    // the one "found something" case that still needs a librarian.
                    await MarkForReviewAsync(
                        request, RequestReviewCategory.ProviderDisagreement,
                        "More than one high-confidence automatic copy was found.", cancellationToken);
                    await attempts.SaveChangesAsync(cancellationToken);
                    await requests.SaveChangesAsync(cancellationToken);
                    continue;
                }

                if (autoEligible.Length == 0)
                {
                    if (languageExcluded.Length > 0)
                    {
                        // Something was found, but only in a language the requester
                        // didn't ask for -- a preference decision, not a trust/safety
                        // judgment, so it goes to them (SELFSERV-1), not just an admin.
                        await MarkForReviewAsync(
                            request, RequestReviewCategory.PreferenceAmbiguity,
                            "A copy was found, but not in English.", cancellationToken,
                            languageExcluded.Select(option =>
                                RequestReviewCandidateRecord.From(format.Id, option))
                                .ToArray());
                        await attempts.SaveChangesAsync(cancellationToken);
                        await requests.SaveChangesAsync(cancellationToken);
                        continue;
                    }

                    // Nothing found yet, not a failure — leave the request in the
                    // automatic queue. The cooldown above means this format is tried
                    // again once it elapses, with no librarian action needed.
                    await attempts.SaveChangesAsync(cancellationToken);
                    await availability.ReconcileAsync(request, format, cancellationToken);
                    continue;
                }

                if (await AcquireOptionAsync(request, format, autoEligible[0], cancellationToken))
                {
                    processed++;
                }
                else
                {
                    // The failed format is now in review, but another requested
                    // format can still be fulfilled automatically.
                    continue;
                }
            }
        }

        return processed;
    }

    internal static readonly TimeSpan SourceSearchDecisionDeadline = TimeSpan.FromMinutes(6);

    internal sealed record BuiltInLookup(ProviderAttempt Attempt, IReadOnlyList<FulfillmentOption> Found);

    internal sealed class SourceRound(AutomaticRequestFulfillmentService builtIn)
    {
        public bool HasExternalSources { get; set; }

        public Dictionary<Guid, List<BuiltInLookup>> BuiltInLookups { get; } = [];

        private readonly Dictionary<Guid, FulfillmentOption> _builtInWinners = [];

        public async Task SearchBuiltInAsync(
            BookRequest request, RequestFormat format, CancellationToken searchDeadline, CancellationToken cancellationToken)
        {
            var refreshLegacyReview = IsLegacyCollapsedPreferenceReview(request);
            var lookups = await builtIn.SearchBuiltInAsync(request, format, refreshLegacyReview, searchDeadline, cancellationToken);
            BuiltInLookups.Add(format.Id, lookups);

            // Leave a held review to the existing built-in review path. Its copy may require a person's decision.
            if (request.Status == RequestStatus.NeedsReview && !refreshLegacyReview &&
                request.ReviewCandidates.Any(candidate => candidate.RequestFormatId == format.Id))
            {
                return;
            }

            var declined = request.DeclinedCandidates.Where(candidate => candidate.RequestFormatId == format.Id)
                .Select(candidate => (candidate.ProviderId, candidate.ProviderResultId))
                .ToHashSet(StringTupleComparer.OrdinalIgnoreCase);
            var candidates = lookups.SelectMany(lookup => lookup.Found)
                .Where(option => !option.RequiresLanguageConfirmation && !option.RequiresApproval &&
                    !CandidatePolicy.IsBlocked(option) && !declined.Contains((option.ProviderId, option.ProviderResultId)) &&
                    (format.MediaType != RequestMediaType.Audiobook || AudiobookFormatPolicy.IsUsableForAutomaticAcquisition(option.Format)))
                .ToArray();
            var candidate = candidates.Length == 1 ? candidates[0] : null;
            if (format.MediaType == RequestMediaType.Audiobook && candidates.Length > 0 &&
                candidates.All(option => string.Equals(option.ProviderId, candidates[0].ProviderId, StringComparison.OrdinalIgnoreCase)))
            {
                var preference = await builtIn.GetNarrationPreferenceAsync(request.UserId, cancellationToken);
                candidate = AudiobookCandidateSelector.Select(candidates, preference).Winner;
            }

            if (candidate is not null)
            {
                // Enabled built-in catalogs already resolve the requested work before returning an automatic option.
                _builtInWinners.Add(format.Id, candidate with
                {
                    MatchBasis = candidate.MatchBasis ?? BookMatchBasis.StrictTitleAuthor,
                    HasPlausibleTitle = true
                });
            }
        }

        public bool HasBuiltInWinner(Guid formatId) => _builtInWinners.ContainsKey(formatId);

        public bool PrefersBuiltIn(RequestFormat format, FulfillmentOption external)
        {
            if (!_builtInWinners.TryGetValue(format.Id, out var builtInCopy))
            {
                return false;
            }

            var confidence = CandidateConfidence.Classify(builtInCopy).CompareTo(CandidateConfidence.Classify(external));
            if (confidence != 0)
            {
                return confidence < 0;
            }

            // The catalog match does not expose a release parser's author score. Compare the title/author match tier
            // above and the common release facts here.
            var catalog = builtInCopy with { AuthorAffinity = null };
            var provider = external with { AuthorAffinity = null };
            return ReferenceEquals(ExternalCandidateRanker.Rank([catalog, provider], format.MediaType)[0], catalog);
        }
    }

    private async Task<List<BuiltInLookup>> SearchBuiltInAsync(
        BookRequest request, RequestFormat format, bool refreshLegacyReview,
        CancellationToken searchDeadline, CancellationToken cancellationToken)
    {
        // Written once the pass knows whether it can act on them: a find that has to be deferred records nothing.
        var lookups = new List<BuiltInLookup>();
        foreach (var provider in providers)
        {
            var latestAttempt = await attempts.FindLatestForFormatAsync(
                format.Id, provider.Id, cancellationToken);
            // A pre-evidence review needs one immediate refresh even
            // when its earlier lookup is inside the normal cooldown.
            // A lookup the restricted-copy hold deferred is due again as soon as the hold ends, however it ends.
            if (!refreshLegacyReview && HasRecentAttempt(latestAttempt, request) &&
                !(restrictedGate is not null &&
                  await restrictedGate.HoldHasEndedAsync(request, format, latestAttempt, cancellationToken)))
            {
                continue;
            }

            using var providerDeadline = CancellationTokenSource.CreateLinkedTokenSource(searchDeadline);
            providerDeadline.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                providerDeadline.Token.ThrowIfCancellationRequested();
                if (!await provider.IsReadyAsync(providerDeadline.Token))
                {
                    // A catalog still importing should not begin its retry cooldown on a lookup that never ran.
                    continue;
                }

                var providerOptions = await provider.FindDirectAcquisitionsAsync(
                    request.WorkId,
                    format.MediaType,
                    providerDeadline.Token);
                var onlyExcludedAudiobookFormats = format.MediaType == RequestMediaType.Audiobook &&
                                                   providerOptions.Count > 0 &&
                                                   providerOptions.All(option =>
                                                       !AudiobookFormatPolicy.IsUsableForAutomaticAcquisition(option.Format));
                lookups.Add(new BuiltInLookup(new ProviderAttempt(
                    request.Id, format.Id, provider.Id,
                    providerOptions.Count == 0 || onlyExcludedAudiobookFormats
                        ? ProviderAttemptOutcome.NoMatch
                        : ProviderAttemptOutcome.CandidatesFound,
                    providerOptions.Count == 0
                        ? "No high-confidence automatic copy was found."
                        : onlyExcludedAudiobookFormats
                            ? "The provider reported only audiobook formats excluded from automatic acquisition."
                        : DescribeProviderCandidates(providerOptions),
                    clock.UtcNow,
                    nextEligibleCheckAtUtc: null), providerOptions));
            }
            // Unreadable data counts too: left uncaught it ends the pass with nothing recorded, and a request never
            // looked at sorts first, so the same one would end every later pass.
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                exception is HttpRequestException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
            {
                lookups.Add(new BuiltInLookup(new ProviderAttempt(
                    request.Id, format.Id, provider.Id, ProviderAttemptOutcome.Failed,
                    DescribeProviderFailure(exception),
                    clock.UtcNow,
                    nextEligibleCheckAtUtc: null).AsSourceFailure(), []));
            }
        }

        return lookups;
    }

    /// <summary>
    /// Acquires one already-chosen option and records the outcome -- shared by
    /// the automatic single-match path above and by
    /// <see cref="ResolvePreferenceAmbiguityAsync"/> ("get it anyway"), which
    /// hands this the specific candidate the requester picked instead of an
    /// automatically-selected one.
    /// </summary>
    private async Task<bool> AcquireOptionAsync(
        BookRequest request,
        RequestFormat format,
        FulfillmentOption option,
        CancellationToken cancellationToken,
        bool confirmLowConfidenceMatch = false,
        SearchVariantRef? searchVariant = null)
    {
        ManualImportResult result;
        try
        {
            var (acquired, identityFailure) = await acquisition.AcquireEvaluateAndVerifyAsync(
                request.Id,
                format.Id,
                option.ProviderId,
                option.ProviderResultId,
                cancellationToken,
                confirmLowConfidenceMatch,
                isAutomaticAcquisition: true,
                searchVariant: searchVariant);
            result = acquired;
            if (identityFailure is not null)
            {
                request.RecordAutomaticCandidateFailure(
                    format.Id, option.ProviderId, option.ProviderResultId, identityFailure, clock.UtcNow);
                result = ManualImportResult.Invalid(identityFailure);
            }
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            // A transport-level failure mid-download (e.g. the source
            // closing an idle connection partway through a multi-file
            // audiobook fetch), or the security/approval pipeline
            // rejecting the asset's state (AutomatedSecurityPipeline
            // throws InvalidOperationException when approval fails
            // for a reason other than an identity mismatch), must not
            // abort the whole batch — every other pending request
            // would silently stop being processed until the next
            // poll. Treat it exactly like an acquisition failure
            // below: unlike a search-phase failure (see
            // DescribeProviderFailure), this sends the request to
            // review rather than retrying on its own, so the reason
            // should not claim otherwise.
            result = ManualImportResult.Invalid(
                $"The file could not be processed: {exception.Message}")
                with { SourceFailed = exception is HttpRequestException or TaskCanceledException };
        }

        if (result.Outcome == ManualImportOutcome.Deferred)
        {
            // Nothing was started, so nothing failed: no ledger row and no review.
            return false;
        }

        if (result.Outcome == ManualImportOutcome.TransferInterrupted)
        {
            format.MarkAcquisitionFailed(clock.UtcNow);
            var retryAt = clock.UtcNow.AddMinutes(2);
            attempts.Add(new ProviderAttempt(
                request.Id, format.Id, option.ProviderId, ProviderAttemptOutcome.Failed,
                result.Error!, clock.UtcNow, nextEligibleCheckAtUtc: retryAt).AsSourceFailure(result.SourceFailed));
            await attempts.SaveChangesAsync(cancellationToken);
            await requests.SaveChangesAsync(cancellationToken);
            return false;
        }

        if (result.Outcome == ManualImportOutcome.AcquisitionInProgress)
        {
            // Protocol v2: the provider accepted a durable job rather than
            // returning bytes immediately. AcquisitionJobPollingService
            // drives it to completion (or a real failure) in the
            // background -- this is progress, not a failure, and must not
            // route to review (mirrors ExternalProviderRecheckService's
            // same check).
            attempts.Add(new ProviderAttempt(
                request.Id, format.Id, option.ProviderId, ProviderAttemptOutcome.Submitted,
                "A high-confidence copy acquisition was submitted and is being tracked to completion.",
                clock.UtcNow, nextEligibleCheckAtUtc: null, providerAcquisitionJobId: result.ProviderAcquisitionJobId));
            await attempts.SaveChangesAsync(cancellationToken);
            return true;
        }

        if (result.Outcome == ManualImportOutcome.PolicyBlocked)
        {
            // The source's policy refused this copy before anything was sent: nothing failed and nothing needs a person.
            // Recorded as found-but-not-requested, with the usual retry pause so the next pass does not ask again at once.
            attempts.Add(new ProviderAttempt(
                request.Id, format.Id, option.ProviderId, ProviderAttemptOutcome.CandidatesFound,
                result.Error ?? "The source's policy does not allow this copy.", clock.UtcNow,
                nextEligibleCheckAtUtc: clock.UtcNow.Add(CandidatePolicy.RetryCooldown)));
            await attempts.SaveChangesAsync(cancellationToken);
            return false;
        }

        if (result.Outcome != ManualImportOutcome.Success)
        {
            format.MarkAcquisitionFailed(clock.UtcNow);
            // A person is asked to confirm a match or release: that is a question, not a failed acquisition, so the
            // ledger must not draw it as an error. The format is still handed to a person either way (that mark is how
            // admission and supervised search know it waits on one), so review and the format's state are unchanged.
            var needsConfirmation = result.Outcome is ManualImportOutcome.LowConfidenceMatchConfirmationRequired
                or ManualImportOutcome.ReleaseConfirmationRequired;
            attempts.Add(new ProviderAttempt(
                request.Id, format.Id, option.ProviderId,
                needsConfirmation ? ProviderAttemptOutcome.CandidatesFound : ProviderAttemptOutcome.Failed,
                result.Error ?? "The automatic copy could not be acquired.", clock.UtcNow,
                nextEligibleCheckAtUtc: null).AsSourceFailure(result.SourceFailed));
            await MarkForReviewAsync(
                request, RequestReviewCategory.SecurityOrIdentityFailure,
                result.Error ?? "The automatic copy could not be acquired.", cancellationToken);
            await attempts.SaveChangesAsync(cancellationToken);
            await requests.SaveChangesAsync(cancellationToken);
            return false;
        }

        attempts.Add(new ProviderAttempt(
            request.Id, format.Id, option.ProviderId, ProviderAttemptOutcome.Acquired,
            AudiobookFormatPolicy.DescribeAcquiredOption(option), clock.UtcNow,
            nextEligibleCheckAtUtc: null));
        await attempts.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// SELFSERV-1: the requester accepted a specific
    /// <see cref="RequestReviewCategory.PreferenceAmbiguity"/> candidate ("get
    /// it anyway"), scoped to their own request -- mirrors
    /// <c>DeliveryAttemptService.RetryAsync</c>'s owner-check shape.
    /// </summary>
    public Task<PreferenceAmbiguityResolutionOutcome> ResolvePreferenceAmbiguityAsync(
        Guid requestId, Guid candidateId, uint? expectedVersion, CancellationToken cancellationToken)
        => ResolveWithPreferenceAsync(requestId, candidateId, expectedVersion, false, cancellationToken);

    public async Task<PreferenceAmbiguityResolutionOutcome> ResolveWithPreferenceAsync(
        Guid requestId, Guid candidateId, uint? expectedVersion, bool alwaysAccept, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return PreferenceAmbiguityResolutionOutcome.Unauthenticated;
        }

        // The pre-lock lookup deliberately uses the projected view, not
        // FindOwnedRequestAsync -- a tracking query here would be cached by
        // EF's identity map, so the "reload" inside the lock below would
        // silently return that same stale tracked instance instead of a
        // fresh row (missing the concurrent-update case F4 exists to catch).
        // Mirrors BookRequestService.TransitionAsync's FindViewAsync usage.
        var initial = await requests.FindViewAsync(requestId, userId, cancellationToken);
        if (initial is null)
        {
            return PreferenceAmbiguityResolutionOutcome.NotFound;
        }

        return await requests.InCreateRequestScopeAsync(userId, initial.WorkId, async token =>
        {
            var request = await requests.FindOwnedRequestAsync(requestId, userId, token);
            if (request is null || !IsActiveParticipant(request, userId)) return PreferenceAmbiguityResolutionOutcome.NotFound;
            if (await IsLibrarianDecisionAsync(request, userId, token))
                return PreferenceAmbiguityResolutionOutcome.LibrarianReviewRequired;
            if (preferences is not null && !await preferences.WasAskedAsync(request, userId, token))
                return PreferenceAmbiguityResolutionOutcome.NotAsked;
            return await AcceptCandidateAsync(request, candidateId, expectedVersion, userId, alwaysAccept, null, token);
        }, cancellationToken);
    }

    // Explicit product questions have their own consent path. For any other review, what the requester is shown decides
    // what they may answer, so the page and the API cannot disagree.
    private async Task<bool> IsLibrarianDecisionAsync(BookRequest request, Guid userId, CancellationToken cancellationToken) =>
        request.QuestionKind is null &&
        (await requests.FindViewAsync(request.Id, userId, cancellationToken))?.NeedsReview is { CanAnswer: false };

    /// <summary>Admin counterpart of <see cref="ResolvePreferenceAmbiguityAsync"/> -- no ownership check, additive per SELFSERV-1.</summary>
    public async Task<PreferenceAmbiguityResolutionOutcome> AdminResolvePreferenceAmbiguityAsync(
        Guid requestId, Guid candidateId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        // See the remark on ResolvePreferenceAmbiguityAsync -- FindAdminViewAsync
        // is a projection, so it does not pre-track the entity the lock's
        // reload needs to actually re-read.
        var initial = await requests.FindAdminViewAsync(requestId, cancellationToken);
        if (initial is null)
        {
            return PreferenceAmbiguityResolutionOutcome.NotFound;
        }

        var actorUserId = currentUser.UserId;
        return await requests.InCreateRequestScopeAsync(actorUserId ?? Guid.Empty, initial.Request.WorkId, async token =>
        {
            var request = await requests.FindRequestForAdminAsync(requestId, token);
            return request is null
                ? PreferenceAmbiguityResolutionOutcome.NotFound
                : await AcceptCandidateAsync(request, candidateId, expectedVersion, actorUserId, false, null, token);
        }, cancellationToken);
    }

    /// <summary>
    /// SELFSERV-1: the requester declined every offered candidate ("keep
    /// looking"), scoped to their own request. Returns the request to
    /// automatic acquisition, which will try again once each provider's retry
    /// cooldown elapses.
    /// </summary>
    public async Task<PreferenceAmbiguityResolutionOutcome> DismissPreferenceAmbiguityAsync(
        Guid requestId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return PreferenceAmbiguityResolutionOutcome.Unauthenticated;
        }

        var initial = await requests.FindViewAsync(requestId, userId, cancellationToken);
        if (initial is null)
        {
            return PreferenceAmbiguityResolutionOutcome.NotFound;
        }

        return await requests.InCreateRequestScopeAsync(userId, initial.WorkId, async token =>
        {
            var request = await requests.FindOwnedRequestAsync(requestId, userId, token);
            if (request is null || !IsActiveParticipant(request, userId)) return PreferenceAmbiguityResolutionOutcome.NotFound;
            if (await IsLibrarianDecisionAsync(request, userId, token))
                return PreferenceAmbiguityResolutionOutcome.LibrarianReviewRequired;
            if (preferences is not null && !await preferences.WasAskedAsync(request, userId, token))
                return PreferenceAmbiguityResolutionOutcome.NotAsked;
            return await DismissAsync(request, expectedVersion, userId, token);
        }, cancellationToken);
    }

    /// <summary>Admin counterpart of <see cref="DismissPreferenceAmbiguityAsync"/> -- no ownership check.</summary>
    public async Task<PreferenceAmbiguityResolutionOutcome> AdminDismissPreferenceAmbiguityAsync(
        Guid requestId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var initial = await requests.FindAdminViewAsync(requestId, cancellationToken);
        if (initial is null)
        {
            return PreferenceAmbiguityResolutionOutcome.NotFound;
        }

        var actorUserId = currentUser.UserId;
        return await requests.InCreateRequestScopeAsync(actorUserId ?? Guid.Empty, initial.Request.WorkId, async token =>
        {
            var request = await requests.FindRequestForAdminAsync(requestId, token);
            return request is null
                ? PreferenceAmbiguityResolutionOutcome.NotFound
                : await DismissAsync(request, expectedVersion, actorUserId, token);
        }, cancellationToken);
    }

    /// <summary>Accepts only a current question to which every active requester has already consented.</summary>
    public async Task<bool> AcceptBySavedPreferencesAsync(Guid requestId, CancellationToken cancellationToken)
    {
        if (preferences is null) return false;
        var initial = await requests.FindAdminViewAsync(requestId, cancellationToken);
        if (initial is null) return false;
        return await requests.InCreateRequestScopeAsync(Guid.Empty, initial.Request.WorkId, async token =>
        {
            var request = await requests.FindRequestForAdminAsync(requestId, token);
            if (request is null || request.RequiresManualFulfillment || request.Status != RequestStatus.NeedsReview ||
                request.QuestionKind is not { } kind || request.ReviewCandidates.Count != 1 || !request.ActiveRequesterIds.Any()) return false;
            var candidate = request.ReviewCandidates.Single();
            if ((await preferences.MissingAsync(request.ActiveRequesterIds, kind, candidate.Language, token)).Count != 0) return false;
            // A saved preference starts a download without anyone looking, so it waits for the restricted-copy hold like
            // any other automatic download. The question stays open and is accepted on the pass after the hold ends.
            if (restrictedGate is not null &&
                request.Formats.SingleOrDefault(candidateFormat => candidateFormat.Id == candidate.RequestFormatId) is { } questionFormat &&
                await restrictedGate.EvaluateAsync(request, questionFormat, token) != RestrictedCopyGateDecision.Proceed)
            {
                return false;
            }

            return await AcceptCandidateAsync(request, candidate.Id, null, null, false, "Accepted by your saved preferences.", token)
                == PreferenceAmbiguityResolutionOutcome.Resolved;
        }, cancellationToken);
    }

    /// <summary>
    /// Callers reload <paramref name="request"/> fresh inside the work lock before checking its version or authorizing a choice.
    /// </summary>
    private async Task<PreferenceAmbiguityResolutionOutcome> AcceptCandidateAsync(
        BookRequest request, Guid candidateId, uint? expectedVersion, Guid? actorUserId, bool alwaysAccept,
        string? acceptanceReason, CancellationToken cancellationToken)
    {
        if (expectedVersion is not null && request.Version != expectedVersion)
        {
            return PreferenceAmbiguityResolutionOutcome.Conflict;
        }

        RequestReviewCandidate candidate;
        var savedKind = request.QuestionKind;
        var offeredPreference = request.ReviewCandidates.SingleOrDefault(c => c.Id == candidateId);
        if (alwaysAccept && (preferences is null || actorUserId is null || savedKind is null || offeredPreference is null ||
            offeredPreference.RequestFormatId != request.QuestionFormatId || AcquisitionPreferenceService.Key(savedKind.Value, offeredPreference.Language) is null))
            return PreferenceAmbiguityResolutionOutcome.InvalidPreference;
        IReadOnlyList<MediaAsset>? reserved = null;
        if (request.QuestionKind == AcquisitionQuestionKind.DramatizedOnly)
        {
            var offered = request.ReviewCandidates.SingleOrDefault(c => c.Id == candidateId && c.RequestFormatId == request.QuestionFormatId);
            if (questions is null || offered?.ProviderId != AcquisitionQuestionService.ReservedProvider ||
                !Guid.TryParse(offered.ProviderResultId, out var assetId) ||
                (reserved = await questions.ReservedAssetsAsync(assetId, offered.RequestFormatId, cancellationToken)) is null)
                return PreferenceAmbiguityResolutionOutcome.NotFound;
        }
        // Accepting spends the question, so everything that could stop the download is settled first: while another copy
        // is approved, or the queue is paused or full, the question stays open instead of losing the copy that was chosen.
        // A reserved copy is already downloaded.
        if (reserved is null && offeredPreference is not null && await acquisition.HasCompetingApprovalAsync(
                offeredPreference.RequestFormatId, offeredPreference.ProviderId, offeredPreference.ProviderResultId,
                cancellationToken))
        {
            return PreferenceAmbiguityResolutionOutcome.Held;
        }

        using var slot = reserved is null && offeredPreference is not null
            ? await workflows.TryStartAsync(offeredPreference.RequestFormatId, cancellationToken)
            : null;
        if (slot is { Granted: false })
        {
            return PreferenceAmbiguityResolutionOutcome.Deferred;
        }

        try
        {
            candidate = request.AcceptReviewCandidate(candidateId, actorUserId, clock.UtcNow, acceptanceReason);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return PreferenceAmbiguityResolutionOutcome.NotFound;
        }

        var format = request.Formats.Single(candidateFormat => candidateFormat.Id == candidate.RequestFormatId);
        if (alwaysAccept) await preferences!.RememberAsync(actorUserId!.Value, savedKind!.Value, candidate.Language, cancellationToken);
        await requests.SaveChangesAsync(cancellationToken);

        if (reserved is not null)
        {
            await questions!.RetryReserveAsync(reserved, cancellationToken);
            return PreferenceAmbiguityResolutionOutcome.Resolved;
        }

        var option = new FulfillmentOption(
            candidate.ProviderId, candidate.ProviderResultId, request.WorkId, EditionId: null,
            format.MediaType, OptionKind.DirectAcquisition, AcquisitionMethod.DirectDownload,
            Format: null, candidate.Language, Quality: null, Availability: null, Cost: null, Currency: null,
            LicenseOrUsageStatus: null, DrmStatus: null, ExternalActionUri: null, ProviderData: null);

        // Whether or not the acquisition itself succeeds, the review action
        // has been resolved -- a failure already re-flags the request as
        // SecurityOrIdentityFailure via AcquireOptionAsync, which the caller
        // will see on its next load.
        await AcquireOptionAsync(
            request, format, option, cancellationToken, confirmLowConfidenceMatch: true,
            searchVariant: SearchVariantRef.FromStored(candidate.SearchVariant));
        return PreferenceAmbiguityResolutionOutcome.Resolved;
    }

    /// <summary>See the remark on <see cref="AcceptCandidateAsync"/> -- same locking contract.</summary>
    private async Task<PreferenceAmbiguityResolutionOutcome> DismissAsync(
        BookRequest request, uint? expectedVersion, Guid? actorUserId, CancellationToken cancellationToken)
    {
        if (expectedVersion is not null && request.Version != expectedVersion)
        {
            return PreferenceAmbiguityResolutionOutcome.Conflict;
        }

        var declined = request.ReviewCandidates.Select(candidate => (candidate.ProviderId, candidate.ProviderResultId)).ToArray();
        try
        {
            request.DismissReviewPreference(actorUserId, clock.UtcNow);
        }
        catch (InvalidOperationException)
        {
            return PreferenceAmbiguityResolutionOutcome.NotFound;
        }

        await requests.SaveChangesAsync(cancellationToken);
        // "Keep looking": the person declined each offered copy. Weak, because it is a preference, not a check.
        foreach (var (providerId, providerResultId) in declined)
            await outcomes.ReportAsync(DecisionOutcomeKind.RequesterDeclined, "requester-keep-looking", DecisionOutcomeStrength.Weak,
                DecisionOutcomeTarget.Candidate(request.Id, providerId, providerResultId), cancellationToken);
        return PreferenceAmbiguityResolutionOutcome.Resolved;
    }

    /// <summary>
    /// <see cref="IRequestRepository.FindOwnedRequestAsync"/>
    /// deliberately still returns a request for a withdrawn participant (so
    /// BookRequestService.TransitionAsync can let them reopen it), so a
    /// requester-facing review resolution must check active participation
    /// itself rather than relying on the lookup to have done it.
    /// </summary>
    private static bool IsActiveParticipant(BookRequest request, Guid userId) =>
        request.Participants.Any(participant => participant.UserId == userId && participant.WithdrawnAtUtc is null);

    /// <summary>
    /// Whether this provider was already asked about this format recently
    /// enough to skip asking it again — nothing has changed since (no status
    /// change) and the cooldown has not elapsed yet. Cancelling and reopening
    /// a request, or a librarian's manual recheck, updates
    /// <see cref="BookRequest.StatusChangedAtUtc"/>, which is what lets this
    /// bypass the cooldown immediately instead of waiting out the full period.
    /// </summary>
    private bool HasRecentAttempt(ProviderAttempt? attempt, BookRequest request)
    {
        if (attempt is null || attempt.AttemptedAtUtc < request.StatusChangedAtUtc) return false;
        if (attempt.NextEligibleCheckAtUtc is { } nextEligibleCheckAtUtc)
            return nextEligibleCheckAtUtc > clock.UtcNow;
        return attempt.AttemptedAtUtc >= clock.UtcNow - RetryCooldown;
    }

    /// <returns>
    /// Whether anything was actually recorded. False only when the request is
    /// already under review for an unrelated reason and this format's own
    /// candidates genuinely cannot be added to it.
    /// </returns>
    private async Task<bool> MarkForReviewAsync(
        BookRequest request,
        RequestReviewCategory category,
        string reason,
        CancellationToken cancellationToken,
        IReadOnlyList<RequestReviewCandidateInput>? candidateOptions = null)
    {
        var refreshLegacyReview = category == RequestReviewCategory.PreferenceAmbiguity &&
                                  candidateOptions is { Count: > 0 } &&
                                  IsLegacyCollapsedPreferenceReview(request);

        // A different format of this same request can complete its own
        // lookup earlier in the same ProcessPendingAsync pass and already
        // have flipped the status to NeedsReview/PreferenceAmbiguity. That
        // format's candidates must be added, not silently dropped (the old
        // behavior here) or have RefreshPreferenceReview wipe them out
        // (that method replaces the whole candidate list, not just this
        // format's slice).
        var candidateFormatId = candidateOptions is { Count: > 0 }
            ? candidateOptions.Select(option => option.RequestFormatId).First()
            : (Guid?)null;
        var addToExistingReview = !refreshLegacyReview &&
            category == RequestReviewCategory.PreferenceAmbiguity &&
            candidateFormatId is not null &&
            request.Status == RequestStatus.NeedsReview &&
            request.ReviewCategory == RequestReviewCategory.PreferenceAmbiguity &&
            request.ReviewCandidates.All(candidate => candidate.RequestFormatId != candidateFormatId);

        if (request.Status != RequestStatus.PendingAcquisition && !refreshLegacyReview && !addToExistingReview)
        {
            return false;
        }

        var view = await requests.FindAdminViewAsync(request.Id, cancellationToken);
        var workTitle = view?.Request.WorkTitle ?? request.WorkId.ToString();

        // A candidate keeps the title and author the *source* claimed. This
        // used to overwrite both with FL's own catalog facts so a requester
        // never saw raw provider debris -- but it also meant a list of
        // unrelated records rendered as repeated copies of the requested
        // book, which is a worse failure than untidy text: both the requester
        // and the librarian need to see that a source is offering something
        // else. The catalog title is still the fallback when a source named
        // nothing at all, and RequestReviewCandidateRecord flags that case.
        var workAuthor = view?.Request.Authors is { Count: > 0 } authors ? authors[0] : null;
        var candidates = candidateOptions?
            .Select(option => RequestReviewCandidateRecord.WithCatalogFallback(option, workTitle, workAuthor))
            .ToArray();
        if (refreshLegacyReview)
        {
            request.RefreshPreferenceReview(reason, clock.UtcNow, candidates!);
        }
        else if (addToExistingReview)
        {
            request.AddReviewCandidatesForFormat(
                candidateFormatId!.Value, reason, clock.UtcNow, candidates!);
        }
        else
        {
            request.MarkNeedsReview(category, reason, clock.UtcNow, candidates);
        }

        // Admin can still resolve a PreferenceAmbiguity item too (additive,
        // not exclusive), so this fires unconditionally for every category.
        if (!refreshLegacyReview)
        {
            await notifications.RecordRequestNeedsReviewAsync(request.Id, workTitle, reason, cancellationToken);
        }

        // The requester hears of it only when there is one copy to take or leave; comparing several is the librarian's job.
        if (!refreshLegacyReview && category == RequestReviewCategory.PreferenceAmbiguity && request.ReviewCandidates.Count == 1)
        {
            foreach (var requesterId in request.ActiveRequesterIds)
            {
                await notifications.RecordPreferenceAmbiguityAsync(requesterId, request.Id, workTitle, reason, cancellationToken);
            }
        }

        return true;
    }

    private static string DescribeProviderFailure(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: { } statusCode } =>
            $"The automatic provider returned HTTP {(int)statusCode}; it will be tried again automatically.",
        OperationCanceledException =>
            "The automatic provider timed out; it will be tried again automatically.",
        _ => "The automatic provider could not be reached; it will be tried again automatically."
    };

    private static string DescribeProviderCandidates(IReadOnlyList<FulfillmentOption> options) =>
        options.Count == 1 && !string.IsNullOrWhiteSpace(options[0].AutomaticSelectionReason)
            ? options[0].AutomaticSelectionReason!
            : $"Found {options.Count} high-confidence automatic candidate(s).";

    private static bool IsLegacyCollapsedPreferenceReview(BookRequest request) =>
        request.Status == RequestStatus.NeedsReview &&
        request.ReviewCategory == RequestReviewCategory.PreferenceAmbiguity &&
        request.ReviewCandidates.Count == 1 &&
        string.Equals(
            request.StatusHistory.LastOrDefault(entry => !entry.IsNote)?.Reason,
            "Multiple plausible editions were found.",
            StringComparison.Ordinal);

    private async Task<AudiobookNarrationPreference> GetNarrationPreferenceAsync(
        Guid requesterUserId, CancellationToken cancellationToken)
    {
        var account = await accounts.FindAsync(requesterUserId, cancellationToken);
        return account?.AudiobookNarrationPreference ?? AudiobookNarrationPreference.PreferHuman;
    }

    private static string DescribeSameProviderAmbiguity(IReadOnlyList<FulfillmentOption> options)
    {
        const string gutenbergProviderId = "gutendex";
        const int minimumDownloads = 1_000;
        const double dominanceRatio = 3.0;

        var ranked = options.OrderByDescending(option => option.ProviderPopularity ?? 0).ToArray();
        if (ranked.Length >= 2 &&
            ranked.All(option => option.ProviderId.Equals(gutenbergProviderId, StringComparison.OrdinalIgnoreCase) &&
                                 option.ProviderPopularity is > 0) &&
            ranked[1].ProviderPopularity is { } runnerUpDownloads)
        {
            var leading = ranked[0];
            var leadingDownloads = leading.ProviderPopularity!.Value;
            var ratio = leadingDownloads / (double)runnerUpDownloads;
            return $"Project Gutenberg found {ranked.Length} eligible records. Its leading record " +
                   $"(#{leading.ProviderResultId}, {leadingDownloads:N0} downloads) is only " +
                   $"{ratio:0.#}× the runner-up (#{ranked[1].ProviderResultId}, {runnerUpDownloads:N0}). " +
                   $"Automatic selection requires at least {minimumDownloads:N0} downloads and a {dominanceRatio:0.#}× lead.";
        }

        return "Several eligible records were found, but no single record met the automatic-selection rule.";
    }

    private sealed class StringTupleComparer : IEqualityComparer<(string ProviderId, string ProviderResultId)>
    {
        public static readonly StringTupleComparer OrdinalIgnoreCase = new();

        public bool Equals((string ProviderId, string ProviderResultId) x, (string ProviderId, string ProviderResultId) y) =>
            string.Equals(x.ProviderId, y.ProviderId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.ProviderResultId, y.ProviderResultId, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string ProviderId, string ProviderResultId) value) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.ProviderId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.ProviderResultId));
    }
}
