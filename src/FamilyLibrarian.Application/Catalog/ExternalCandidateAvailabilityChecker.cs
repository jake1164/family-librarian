using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Requests;
using System.Runtime.CompilerServices;

namespace FamilyLibrarian.Application.Catalog;

/// <summary>
/// Fans a <see cref="BookIdentity"/> out across every enabled admin
/// -registered external provider. Deliberately not an
/// <see cref="IDirectAcquisitionProvider"/> itself -- <c>DirectAcquisitionService</c>
/// relies on <see cref="IDirectAcquisitionProvider.Id"/> being one
/// compile-time provider per class, while an external provider is an
/// arbitrary-cardinality, admin-registered row; folding the two together
/// would collide that assumption. Same unified <see cref="FulfillmentOption"/>
/// shape as every other direct-acquisition source (Project Gutenberg
/// included) — an external provider's results need no special handling
/// anywhere downstream (UI, recommendation policy, acquire endpoint).
/// </summary>
public sealed class ExternalCandidateAvailabilityChecker(
    Providers.IExternalProviderStore externalProviders,
    Providers.IExternalProviderClient externalProviderClient,
    Providers.ExternalProviderMatchVerifier matchVerifier,
    ICredentialProtector protector,
    ExternalSearchCoalescer? coalescer = null,
    Acquisition.SourceSearchTracker? searchTracker = null)
{
    /// <summary>
    /// A provider whose search call fails is silently skipped — same
    /// "degrade to no results" posture the rest of the fulfillment pipeline
    /// already has. Returned options carry <see cref="FulfillmentOption.WorkId"/>
    /// as <see cref="Guid.Empty"/>; a caller resolving for a real Work should
    /// remap it.
    /// </summary>
    public async Task<IReadOnlyList<FulfillmentOption>> FindAsync(
        BookIdentity identity, RequestMediaType mediaType, CancellationToken cancellationToken)
    {
        var found = new List<FulfillmentOption>();
        var unanswered = false;
        await foreach (var update in FindEachProviderAsync(identity, mediaType, cancellationToken))
        {
            unanswered |= update is UnansweredSourceOptions;
            found.AddRange(update);
        }

        return unanswered ? new UnansweredSourceOptions(found) : found;
    }

    /// <summary>
    /// Emits one completed external provider at a time. This allows the
    /// requester-safe availability run to publish a fast source without
    /// waiting for another registered source.
    /// </summary>
    public async IAsyncEnumerable<IReadOnlyList<FulfillmentOption>> FindUpdatesAsync(
        BookIdentity identity,
        RequestMediaType mediaType,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var options in FindEachProviderAsync(identity, mediaType, cancellationToken))
        {
            if (options.Count > 0)
            {
                yield return options;
            }
        }
    }

    private async IAsyncEnumerable<IReadOnlyList<FulfillmentOption>> FindEachProviderAsync(
        BookIdentity identity,
        RequestMediaType mediaType,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var enabled = await externalProviders.ListEnabledAsync(cancellationToken);
        if (enabled.Count == 0)
        {
            yield break;
        }

        // Each external source is independent. Waiting for one slow source
        // before asking the next would turn a source outage into a delay for
        // all of them, and is especially wrong for browser enrichment.
        var pending = enabled.Select(provider =>
            FindProviderSafelyAsync(provider, identity, mediaType, cancellationToken)).ToList();
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending);
            pending.Remove(completed);
            yield return await completed;
        }
    }

    private async Task<IReadOnlyList<FulfillmentOption>> FindProviderSafelyAsync(
        Domain.Providers.ExternalProvider provider,
        BookIdentity identity,
        RequestMediaType mediaType,
        CancellationToken cancellationToken)
    {
        try
        {
            // This is the browsing path (search badges, work pages), where
            // several callers routinely ask the same provider the same thing.
            // Acquisition and rechecks call FindForProviderAsync directly and
            // always get a fresh response.
            return coalescer is null
                ? await FindForProviderAsync(provider, identity, mediaType, cancellationToken)
                : await coalescer.GetOrAddAsync(
                    ExternalSearchCoalescer.CreateKey(provider, identity, mediaType),
                    token => FindForProviderAsync(provider, identity, mediaType, token),
                    cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new UnansweredSourceOptions([]);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UnansweredSourceOptions([]);
        }
    }

    /// <summary>
    /// Searches one already-enabled provider and independently re-verifies
    /// every result against <paramref name="identity"/> via
    /// <see cref="Providers.ExternalProviderMatchVerifier"/> before stamping
    /// <see cref="FulfillmentOption.MatchBasis"/>/<see cref="FulfillmentOption.RequiresLanguageConfirmation"/>
    /// — the single place that confidence is computed, so every caller
    /// (this class's own <see cref="FindAsync"/> and a caller re-deriving one
    /// specific option before fetching it, e.g. <c>DirectAcquisitionService</c>)
    /// sees the same stamp with no duplicate match calls. Does not itself
    /// catch <see cref="HttpRequestException"/>/<see cref="OperationCanceledException"/>
    /// — a caller re-deriving a single option to fetch needs the real error,
    /// while <see cref="FindAsync"/>'s own aggregation loop degrades it.
    /// </summary>
    /// <param name="administratorInitiated">
    /// True only for a search an administrator explicitly asked for. Such a search must come through this method or
    /// <see cref="SearchVariantAsync"/>, never the coalesced browsing path, so its results reach no other caller.
    /// </param>
    /// <param name="exclusions">
    /// Candidates the caller has already tried and ruled out, including any
    /// record that is the same release as one that failed, so the confirmed
    /// single candidate is nominated from what is left. Null for every
    /// browsing caller, which has nothing to exclude.
    /// </param>
    public async Task<IReadOnlyList<FulfillmentOption>> FindForProviderAsync(
        Domain.Providers.ExternalProvider provider, BookIdentity identity,
        RequestMediaType mediaType, CancellationToken cancellationToken,
        Providers.ExternalCandidateExclusions? exclusions = null,
        Acquisition.SearchVariantRef? variant = null,
        bool administratorInitiated = false,
        bool fallback = false)
    {
        // No variant is the base search, exactly as before variants existed. A variant is the one search that found a
        // candidate, re-run to re-derive it; one the current catalog data no longer plans yields nothing.
        // A copy remembered as found by a per-ISBN search: the base search now carries that ISBN.
        var search = variant is null || variant.IsBase || variant.Kind == Acquisition.SearchVariantKind.Isbn
            ? Acquisition.SearchVariantPlanner.BaseVariant(identity)
            : variant.Kind == Acquisition.SearchVariantKind.AiSuggestion
                ? Acquisition.SearchGuidanceVariants.Restore(identity, variant)
                : Acquisition.SearchVariantPlanner.Plan(identity, mediaType).FirstOrDefault(candidate => candidate.Ref == variant);
        return search is null
            ? []
            : SelectOneStrictCandidate(
                await SearchVariantAsync(
                    provider, identity, mediaType, search, cancellationToken, administratorInitiated, fallback),
                mediaType, exclusions);
    }

    /// <summary>
    /// Searches with <paramref name="variant"/>'s request shape and independently verifies every result against
    /// <paramref name="identity"/> -- the requested work, never the variant that found it -- so a result an
    /// alternate title or series search surfaces is judged exactly like one the base search surfaces. Returns
    /// the options without the single-strict-winner step so a caller can pool several variants first.
    /// </summary>
    public async Task<IReadOnlyList<FulfillmentOption>> SearchVariantAsync(
        Domain.Providers.ExternalProvider provider, BookIdentity identity, RequestMediaType mediaType,
        Acquisition.SearchVariant variant, CancellationToken cancellationToken, bool administratorInitiated = false,
        bool fallback = false)
    {
        using var activity = searchTracker?.Begin(provider.ProviderId);
        var apiKey = provider.HasApiKey
            ? protector.Unprotect(
                Providers.ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
            : null;

        var candidates = await externalProviderClient.SearchAsync(
            provider.BaseUrl,
            apiKey,
            new Providers.ExternalProviderSearchRequest(
                Guid.NewGuid(), mediaType, variant.Work, variant.Edition,
                mediaType == RequestMediaType.Ebook
                    ? new Providers.ExternalProviderSearchConstraints(Formats: Providers.ExternalEbookFormatPolicy.SearchFormats)
                    : null,
                AdministratorInitiated: administratorInitiated,
                // Only ever set by the supervised search and the re-check of what it found, and then only for a
                // provider that declares fallback-search: any other would ignore it and search as usual.
                Fallback: fallback && Acquisition.ProviderInteractionFeatures.SupportsFallbackSearch(provider)),
            cancellationToken);

        var partial = candidates is Providers.PartialSearchResults<Providers.ExternalProviderCandidate>;
        if (candidates.Count == 0)
        {
            return partial ? new Providers.PartialSearchResults<FulfillmentOption>([]) : [];
        }

        var verdicts = await matchVerifier.VerifyAsync(identity, candidates, cancellationToken);

        var candidatesWithVerdicts = candidates.Select(candidate =>
        {
            var verdict = verdicts.GetValueOrDefault(candidate.ProviderReference, Providers.ExternalProviderMatchVerdict.Unconfirmed);
            var policyVerdict = Providers.ExternalReleasePolicy.Evaluate(candidate.Release, mediaType, verdict.AudiobookPart, verdict.IdentityAssessment);
            var releaseVerdict = Providers.UnexplainedReleaseWords.Apply(policyVerdict, candidate, verdict);
            // The same release without its part marker: if that is acceptable,
            // being a fragment is the *only* thing wrong with it.
            var partlessVerdict = Providers.ExternalReleasePolicy.Evaluate(candidate.Release, mediaType, audiobookPart: null, verdict.IdentityAssessment);
            var fragmentOnly = mediaType == RequestMediaType.Audiobook &&
                verdict.AudiobookPart is { Total: > 1 } &&
                releaseVerdict.RequiresConfirmation &&
                !partlessVerdict.IsRejected && !partlessVerdict.RequiresConfirmation;
            return (Candidate: candidate, MatchVerdict: verdict, ReleaseVerdict: releaseVerdict, FragmentOnly: fragmentOnly);
        })
            .Where(candidate => !candidate.ReleaseVerdict.IsRejected)
            .ToArray();

        // Do not put a requester in front of obvious foreign-language copies
        // when the requested/default language has matching candidates. The
        // default comes from LanguageAcceptance, not a hard-coded provider
        // filter, so a future/requested non-English work keeps its own path.
        var acceptedLanguageCandidates = candidatesWithVerdicts
            .Where(candidate => Matching.LanguageAcceptance.IsAcceptedOrUnspecified(
                candidate.Candidate.Edition?.Language, identity.Language))
            .ToArray();
        if (acceptedLanguageCandidates.Length > 0)
        {
            candidatesWithVerdicts = acceptedLanguageCandidates;
        }

        // Possible conversion sources are intentionally a fallback. Once the
        // same response supplies any Safe source, do not make the requester
        // choose a weaker conversion path or spend a limited source download
        // on it. The provider's own ordering never substitutes for this rule.
        if (mediaType == RequestMediaType.Ebook && candidatesWithVerdicts.Any(candidate =>
                Providers.ExternalEbookFormatPolicy.Classify(candidate.Candidate.Release?.Format) ==
                Providers.ExternalEbookFormatTier.Safe))
        {
            candidatesWithVerdicts = candidatesWithVerdicts.Where(candidate =>
                Providers.ExternalEbookFormatPolicy.Classify(candidate.Candidate.Release?.Format) !=
                Providers.ExternalEbookFormatTier.Possible).ToArray();
        }

        var options = candidatesWithVerdicts.Select(candidate =>
        {
            var sourceCandidate = candidate.Candidate;
            return new FulfillmentOption(
                ProviderId: provider.ProviderId,
                ProviderResultId: sourceCandidate.ProviderReference,
                WorkId: Guid.Empty,
                EditionId: null,
                MediaType: mediaType,
                OptionKind: OptionKind.DirectAcquisition,
                AcquisitionMethod: AcquisitionMethod.DirectDownload,
                // A release-name-only source states its container and its
                // language nowhere else, so the verifier's reading of the
                // release name is the fallback for both. Structured evidence
                // still wins whenever the provider supplied it.
                Format: sourceCandidate.Format ?? candidate.MatchVerdict.ReleaseNameFormat,
                Language: sourceCandidate.Edition?.Language ?? candidate.MatchVerdict.ReleaseNameLanguage,
                Quality: sourceCandidate.Release?.QualityTags
                    .FirstOrDefault(tag => string.Equals(tag, "retail", StringComparison.OrdinalIgnoreCase)) is not null
                    ? "retail"
                    : null,
                Availability: null,
                Cost: 0m,
                Currency: null,
                LicenseOrUsageStatus: null,
                DrmStatus: sourceCandidate.Release?.DrmStatus switch
                {
                    Providers.ExternalProviderDrmStatus.None => "none",
                    Providers.ExternalProviderDrmStatus.Encrypted => "encrypted",
                    _ => "unknown"
                },
                ExternalActionUri: null,
                ProviderData: sourceCandidate.ProviderReference,
                MatchBasis: candidate.MatchVerdict.Basis,
                RequiresLanguageConfirmation: candidate.MatchVerdict.RequiresLanguageConfirmation,
                Title: sourceCandidate.Title,
                Author: sourceCandidate.Author,
                CandidateRevision: sourceCandidate.CandidateRevision,
                AcquireToken: sourceCandidate.AcquireToken,
                RequiresReleaseConfirmation: candidate.ReleaseVerdict.RequiresConfirmation,
                ReleaseConcern: candidate.ReleaseVerdict.Reason,
                RequiresApproval: sourceCandidate.Acquisition?.RequiresApproval == true,
                AcquisitionTerms: sourceCandidate.Acquisition,
                PublicationYear: sourceCandidate.Edition?.PublicationYear,
                Publisher: sourceCandidate.Edition?.Publisher,
                SizeBytes: sourceCandidate.Release?.SizeBytes,
                PartCount: sourceCandidate.Release?.PartCount,
                IsAbridged: sourceCandidate.Release?.IsAbridged,
                IsUnabridged: sourceCandidate.Release?.IsUnabridged,
                AdminInspectionUri: sourceCandidate.InspectionUri,
                AdminSourceSummary: sourceCandidate.SourceSummary,
                ReleaseName: sourceCandidate.Release?.Name,
                AuthorAffinity: candidate.MatchVerdict.AuthorAffinity,
                HasPlausibleTitle: candidate.MatchVerdict.HasPlausibleTitle,
                AudiobookPart: mediaType == RequestMediaType.Audiobook ? candidate.MatchVerdict.AudiobookPart : null,
                FragmentOnlyConcern: candidate.FragmentOnly,
                IdentityAssessment: candidate.MatchVerdict.IdentityAssessment,
                AcquisitionAssessment: new Providers.CandidateAcquisitionAssessment(
                    candidate.MatchVerdict.IdentityAssessment?.Decision == Matching.WorkIdentityDecision.Mismatch
                        ? Providers.AcquisitionSuitability.Blocked
                        : candidate.MatchVerdict.IdentityAssessment?.Decision == Matching.WorkIdentityDecision.Ambiguous
                            ? Providers.AcquisitionSuitability.IdentityReview
                            : candidate.FragmentOnly ? Providers.AcquisitionSuitability.NeedsCompanionParts
                            : candidate.ReleaseVerdict.RequiresConfirmation ? Providers.AcquisitionSuitability.EditionReview
                            : Providers.AcquisitionSuitability.EligibleForChecks,
                    (candidate.MatchVerdict.IdentityAssessment?.Contradictions ?? [])
                        .Concat(candidate.MatchVerdict.IdentityAssessment?.Conditions.Select(condition => condition.Reason) ?? []).ToArray()),
                // A "read by <name>" credit in the release name is, for a
                // release-name-only source, the only narration evidence that
                // exists. Reported as Human only when a reader is actually
                // named -- absence stays Unknown and is never inferred.
                NarrationKind: mediaType == RequestMediaType.Audiobook &&
                    candidate.MatchVerdict.ReleaseNameNarrator is not null
                        ? NarrationKind.Human
                        : null,
                Narrator: mediaType == RequestMediaType.Audiobook
                    ? candidate.MatchVerdict.ReleaseNameNarrator
                    : null,
                NarrationEvidence: mediaType == RequestMediaType.Audiobook &&
                    candidate.MatchVerdict.ReleaseNameNarrator is not null
                        ? "The release name credits a named reader."
                        : null);
        }).ToArray();

        if (mediaType == RequestMediaType.Audiobook)
        {
            options = options.Select(option => option.AudiobookPart is null ? option : option with
            {
                ReleaseConcern = $"{option.ReleaseConcern} {Providers.ExternalAudiobookPartSetAssessment.For(option, options).Description}"
            }).ToArray();
        }
        return partial ? new Providers.PartialSearchResults<FulfillmentOption>(options) : options;
    }

    /// <summary>
    /// Several records can spell the same title and observed author exactly.
    /// That is a duplicate, not a meaningful choice, so exactly one keeps the
    /// confirmed <see cref="Matching.BookMatchBasis.StrictTitleAuthor"/> basis
    /// that makes it eligible for unattended acquisition and the rest fall
    /// back to reviewable.
    /// </summary>
    /// <remarks>
    /// The winner comes from <see cref="Providers.ExternalCandidateRanker"/>
    /// rather than response order, so the choice is reproducible: the provider
    /// may return the same set in a different order on the next search, and a
    /// retry loop that advances through candidates needs the ordering to be
    /// the same each time it looks.
    /// <para>
    /// <paramref name="exclusions"/> is how the acquisition path says "these
    /// were already tried and failed": without it, declining the winner would
    /// leave the next search nominating that same record -- or an identical
    /// re-posting of it -- and the request with no confirmed candidate at all.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<FulfillmentOption> SelectOneStrictCandidate(
        IReadOnlyList<FulfillmentOption> options,
        RequestMediaType mediaType,
        Providers.ExternalCandidateExclusions? exclusions)
    {
        var strictCandidates = Providers.CandidateConfidence.Rank(
            options.Where(option =>
                (option.MatchBasis is Matching.BookMatchBasis.StrictTitleAuthor or Matching.BookMatchBasis.StrictTitle) &&
                (!option.RequiresReleaseConfirmation || option.ReleaseConcern == Providers.ExternalReleasePolicy.UnknownDrmConfirmationReason) &&
                !option.RequiresLanguageConfirmation && !option.RequiresApproval && !Providers.CandidatePolicy.IsBlocked(option) &&
                exclusions?.Excludes(option) != true),
            mediaType);
        if (strictCandidates.Count == 0)
        {
            return options;
        }
        var strictWinner = strictCandidates[0];

        return options
            .Select(option => (option.MatchBasis is Matching.BookMatchBasis.StrictTitleAuthor or Matching.BookMatchBasis.StrictTitle) &&
                    !string.Equals(option.ProviderResultId, strictWinner.ProviderResultId, StringComparison.Ordinal)
                ? option with { MatchBasis = null }
                : option)
            .ToArray();
    }

    /// <summary>
    /// One live <c>GET /health</c> probe for <paramref name="provider"/>
    /// (protocol v2 §5), used by <c>ExternalProviderRecheckService</c>'s own
    /// periodic refresh. Kept here rather than duplicated at that call site
    /// since it needs the same API-key unprotect step <see cref="FindForProviderAsync"/>
    /// already does.
    /// </summary>
    public async Task<Providers.ExternalProviderHealth> CheckHealthAsync(
        Domain.Providers.ExternalProvider provider, CancellationToken cancellationToken)
    {
        var apiKey = provider.HasApiKey
            ? protector.Unprotect(
                Providers.ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
            : null;

        return await externalProviderClient.GetHealthAsync(provider.BaseUrl, apiKey, cancellationToken);
    }

    /// <summary>
    /// Reads the provider's manifest and returns its self-declared release version,
    /// so the periodic probe can keep the Sources page's version current without a
    /// manual Test Connection.
    /// </summary>
    public async Task<string> GetManifestVersionAsync(
        Domain.Providers.ExternalProvider provider, CancellationToken cancellationToken)
    {
        var apiKey = provider.HasApiKey
            ? protector.Unprotect(
                Providers.ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
            : null;

        return (await externalProviderClient.GetManifestAsync(provider.BaseUrl, apiKey, cancellationToken)).Version;
    }

    /// <summary>
    /// True when <paramref name="provider"/>'s own last-observed health
    /// explicitly reported its search capability as unavailable (protocol v2
    /// §5's <c>operations.search</c>) — the admin-registered-provider
    /// equivalent of <see cref="IDirectAcquisitionProvider.IsReadyAsync"/>'s
    /// "not ready, don't bother" signal. Reads the cached result of the last
    /// live probe (Test Connection, or <see cref="CheckHealthAsync"/>'s own
    /// periodic refresh) rather than making a fresh call: a broken provider's
    /// own search call already fails cheaply on its own, so the point of
    /// gating here is not to save that call — it's so the reason is recorded
    /// as "known unavailable" instead of looking identical to "no candidates."
    /// A provider that has never been tested (both fields still <see langword="null"/>)
    /// is never treated as unavailable by this check.
    /// </summary>
    public static bool IsKnownSearchUnavailable(Domain.Providers.ExternalProvider provider) =>
        string.Equals(
            provider.CachedSearchOperationStatus,
            nameof(Providers.ProviderOperationalStatus.Unavailable),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Same as <see cref="IsKnownSearchUnavailable"/>, for <c>operations.acquire</c>.</summary>
    public static bool IsKnownAcquireUnavailable(Domain.Providers.ExternalProvider provider) =>
        string.Equals(
            provider.CachedAcquireOperationStatus,
            nameof(Providers.ProviderOperationalStatus.Unavailable),
            StringComparison.OrdinalIgnoreCase);
}
