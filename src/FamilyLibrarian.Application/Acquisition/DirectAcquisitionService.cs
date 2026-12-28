using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Concurrency;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Fetches a file from a bundled free-source provider (e.g. Project Gutenberg) or a
/// registered external provider, and stages it exactly like a manual upload.
/// </summary>
/// <remarks>
/// The option is re-derived server-side from the provider's own search
/// rather than trusting anything client-supplied: the browser only ever
/// sends <c>providerId</c>/<c>providerResultId</c>, never a download URL —
/// re-resolving by the request's own Work/media type is what keeps a
/// tampered or stale client request from making the host fetch an arbitrary
/// address. A <c>providerId</c> that doesn't match any compile-time
/// (DI-registered) provider falls back to a lookup among admin-registered
/// <see cref="Domain.Providers.ExternalProvider"/> rows — the two are otherwise
/// handled identically once a file is in hand.
/// </remarks>
public sealed class DirectAcquisitionService(
    IRequestRepository requests,
    IEnumerable<IDirectAcquisitionProvider> providers,
    IExternalProviderStore externalProviders,
    IExternalProviderClient externalProviderClient,
    IProviderAcquisitionJobStore providerAcquisitionJobs,
    ExternalCandidateAvailabilityChecker externalCandidateChecker,
    ICredentialProtector protector,
    IWorkLookup workLookup,
    AcquisitionStagingService staging,
    IClock clock,
    ActiveAcquisitionTracker activityTracker,
    AcquisitionWorkflowGate workflows,
    AcquisitionAdmissionService admission,
    IAuditWriter audit,
    RestrictedCopyGate? restrictedDiscovery = null) : IAudiobookPartSetMemberAcquirer
{
    private const string NoCapacityMessage =
        "There is no outstanding capacity for this request right now. It stays open; try again when other requests finish.";

    internal static readonly KeyedAsyncLock<Guid> ExternalSubmissionLock = new();

    public Task<ManualImportResult> AcquireMemberAsync(
        Guid requestId,
        Guid requestFormatId,
        string providerId,
        string providerResultId,
        AudiobookPartSetMember member,
        CancellationToken cancellationToken) =>
        AcquireAsync(
            requestId, requestFormatId, providerId, providerResultId, cancellationToken,
            isAutomaticAcquisition: true, partSet: member);

    /// <param name="confirmLowConfidenceMatch">
    /// Required once an external provider's result is only
    /// <see cref="BookMatchBasis.TitleAuthor"/> (or unconfirmed/language-excluded)
    /// -- a reviewable fallback, not a verified identifier -- see
    /// <see cref="ExternalProviderMatchVerifier"/>. No file is fetched until
    /// the caller confirms. Never checked for a compile-time
    /// (DI-registered) <see cref="IDirectAcquisitionProvider"/> such as
    /// Gutenberg -- those are FL-vetted, not arbitrary third-party code.
    /// </param>
    /// <param name="searchVariant">
    /// The search variant that found the candidate (recheck, or a review pick that stored it). Null re-derives by the base
    /// search and then walks the planned variants, so a candidate stored without a key is still found.
    /// </param>
    /// <param name="allowDownloadTimeDrmValidation">
    /// Internal scheduled-recheck path only. It permits a Safe, strict-match
    /// candidate whose *metadata* DRM state is unknown to submit one provider
    /// job, on the condition that the provider validates the downloaded bytes
    /// before publishing an output. It never waives a collection, sample,
    /// Possible-format, encrypted, or low-confidence identity concern.
    /// </param>
    /// <param name="administratorInitiated">
    /// An administrator started this acquisition. The search that re-checks the chosen copy then says so, so a provider
    /// that offers some copies only to an administrator's search still finds the one that was chosen.
    /// </param>
    /// <param name="acknowledgeCompetingDownload">
    /// An administrator was told another copy of this format is approved for download and chose to start this one
    /// anyway. Ignored unless <paramref name="administratorInitiated"/> is also set.
    /// </param>
    /// <param name="supervisedSearch">
    /// The copy was found by a supervised search, so it is re-checked by that same search (docs/04 §6). Only an
    /// administrator may start such a copy, and only while the source is still allowed to be searched that way.
    /// </param>
    public async Task<ManualImportResult> AcquireAsync(
        Guid requestId,
        Guid requestFormatId,
        string providerId,
        string providerResultId,
        CancellationToken cancellationToken,
        bool confirmLowConfidenceMatch = false,
        bool allowDownloadTimeDrmValidation = false,
        bool isAutomaticAcquisition = false,
        AudiobookPartSetMember? partSet = null,
        SearchVariantRef? searchVariant = null,
        PeerSizeEvidence? peerSizeEvidence = null,
        SemanticAssessment.CandidateTriageAuthorization? triageAuthorization = null,
        bool allowAdditionalCopy = false,
        bool administratorInitiated = false,
        bool acknowledgeCompetingDownload = false,
        bool supervisedSearch = false)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return ManualImportResult.Invalid("That request does not exist.");
        }

        var format = request.Formats.FirstOrDefault(format => format.Id == requestFormatId);
        if (format is null)
        {
            return ManualImportResult.Invalid("That format is not part of this request.");
        }

        // Every download starts here, so this is where the queue pause and the workflow limit apply. A caller already
        // inside this format's workflow (the background pass, an audiobook set, an upgrade) shares its slot.
        using var slot = await workflows.TryStartAsync(format.Id, cancellationToken);
        if (!slot.Granted)
        {
            return ManualImportResult.Deferred(slot.Message);
        }

        // Checked after the slot is taken and under the format's lock, so that whatever approves a download can see
        // this one starting, and this one cannot miss an approval already recorded. Nothing is searched or fetched
        // while another approval holds the format.
        var canOverrideApproval = administratorInitiated && acknowledgeCompetingDownload;
        var competing = await FindCompetingCopyAsync(
            format.Id, providerId, providerResultId, verifyApproval: administratorInitiated, cancellationToken);
        if (CompetingCopyRefusal(competing, administratorInitiated, canOverrideApproval) is { } refusal)
        {
            return refusal;
        }

        // A source may have become eligible since the request was submitted, or this request may predate the
        // discovery queue. Keep that first lookup due even if this download completes before the restricted worker.
        if (!supervisedSearch && restrictedDiscovery is not null)
        {
            await restrictedDiscovery.PreserveUnsearchedSourcesAsync(request, format, cancellationToken);
        }

        var provider = providers.FirstOrDefault(
            provider => string.Equals(provider.Id, providerId, StringComparison.OrdinalIgnoreCase));

        var work = await workLookup.FindAsync(request.WorkId, cancellationToken);

        if (provider is not null)
        {
            using var activity = activityTracker.Begin(requestId, requestFormatId, providerId,
                "Checking provider", work?.Title);
            var options = await provider.FindDirectAcquisitionsAsync(request.WorkId, format.MediaType, cancellationToken);
            var option = options.FirstOrDefault(option =>
                string.Equals(option.ProviderResultId, providerResultId, StringComparison.Ordinal));
            if (option is null)
            {
                return ManualImportResult.Invalid("That option is no longer available.");
            }

            using (await ExternalSubmissionLock.AcquireAsync(format.Id, cancellationToken))
            {
                var current = await EvaluateCompetingCopyAsync(
                    await providerAcquisitionJobs.ListActiveForFormatSnapshotAsync(format.Id, cancellationToken),
                    providerId, providerResultId, verifyApproval: canOverrideApproval, probeUnheld: canOverrideApproval, cancellationToken);
                if (CompetingCopyRefusal(current, administratorInitiated, canOverrideApproval) is { } blocked)
                {
                    return blocked;
                }

                if (!await admission.TryResumeAsync(format, cancellationToken))
                {
                    return ManualImportResult.Deferred(NoCapacityMessage);
                }

                await AuditCompetingApprovalAsync(current, requestId, format.Id, providerId, cancellationToken);
            }

            IReadOnlyList<DirectAcquisitionFile> files;
            IProgressReportingDirectAcquisitionProvider? progressProvider = null;
            var progressContext = new DirectAcquisitionRequestContext(requestId, requestFormatId);
            try
            {
                if (provider is IProgressReportingDirectAcquisitionProvider reportingProvider)
                {
                    progressProvider = reportingProvider;
                    activity.SetStage("Downloading");
                    files = await progressProvider.FetchWithProgressAsync(
                        option,
                        progressContext,
                        progress => activity.ReportTransferProgress(
                            progress.BytesReceived, progress.TotalBytes, progress.Stage, progress.IsTransferBaseline),
                        cancellationToken);
                }
                else
                {
                    activity.SetStage("Downloading and preparing files");
                    files = await provider.FetchAsync(option, cancellationToken);
                }
            }
            catch (ResumableDownloadInterruptedException)
            {
                return ManualImportResult.TransferInterrupted();
            }
            catch (HttpRequestException exception)
            {
                return ManualImportResult.Invalid($"The file could not be fetched: {exception.Message}")
                    with { SourceFailed = true };
            }
            catch (InvalidOperationException exception)
            {
                // A bundled provider (e.g. Gutenberg) can reject its own
                // candidate before any download starts — most commonly an
                // audiobook bundle over the configured track limit. Report it
                // the same clean way the automatic poller does instead of
                // letting it surface as an unhandled failure.
                return ManualImportResult.Invalid($"The file could not be processed: {exception.Message}");
            }
            catch (IOException exception)
            {
                return ManualImportResult.Invalid($"The file could not be processed: {exception.Message}");
            }

            if (files.Count == 0)
            {
                if (progressProvider is not null) await progressProvider.FinishAcquisitionAsync(progressContext);
                return ManualImportResult.Invalid("The provider returned no file for that option.");
            }

            activity.SetStage("Processing files");

            ManualImportResult stagedResult;
            try
            {
                if (files.Count == 1)
                {
                    await using var content = files[0].Content;
                    stagedResult = await staging.StageAsync(
                        request, format, content, files[0].Filename, providerId, AuditActions.DirectAcquisitionStaged,
                        candidateTitle: work?.Title, candidateAuthor: work?.PrimaryAuthor,
                        // Built-in source attestation: Gutenberg/LibriVox verify title/author with FL's own
                        // matcher before offering a candidate. A statement about the source, not the file.
                        provenance: AssetProvenance.BuiltInProvider(), cancellationToken);
                }
                else
                {
                    stagedResult = await staging.StageBundleAsync(
                        request, format, files, providerId, AuditActions.DirectAcquisitionStaged,
                        candidateTitle: work?.Title, candidateAuthor: work?.PrimaryAuthor,
                        provenance: AssetProvenance.BuiltInProvider(), cancellationToken);
                }
            }
            finally
            {
                if (files.Count > 1)
                {
                    foreach (var file in files)
                        await file.Content.DisposeAsync();
                }
                // A caller cancellation can represent host shutdown; preserve a
                // completed ZIP so the next attempt can reuse it after restart.
                if (progressProvider is not null && !cancellationToken.IsCancellationRequested)
                    await progressProvider.FinishAcquisitionAsync(progressContext);
            }

            return stagedResult;
        }

        var externalProvider = await externalProviders.FindByProviderIdAsync(providerId, cancellationToken);
        if (externalProvider is null || !externalProvider.IsEnabled)
        {
            return ManualImportResult.Invalid("That provider is not available.");
        }

        if (supervisedSearch)
        {
            if (!administratorInitiated || !externalProvider.FallbackSearchEnabled ||
                !ProviderInteractionFeatures.SupportsFallbackSearch(externalProvider))
            {
                return ManualImportResult.Invalid(
                    $"{externalProvider.DisplayName} is not set up for supervised searches.");
            }

            // These sources are only ever sent the base search, here as when the copy was found.
            searchVariant = null;
        }

        if (isAutomaticAcquisition && !confirmLowConfidenceMatch &&
            externalProvider.EffectiveConfidence(format.MediaType) == ProviderConfidenceLevel.SuggestOnly)
        {
            return ManualImportResult.LowConfidenceMatchConfirmationRequired();
        }

        if (ExternalCandidateAvailabilityChecker.IsKnownSearchUnavailable(externalProvider))
        {
            return ManualImportResult.Invalid(
                $"{externalProvider.DisplayName}'s search capability was last reported unavailable " +
                $"(checked {externalProvider.LastTestedAtUtc:u}). Re-test the provider in Admin → External " +
                "Providers, or wait for its next scheduled recheck.");
        }

        var identity = new BookIdentity(
            work?.Title ?? string.Empty, work?.PrimaryAuthor, work?.Isbn13s ?? [],
            work?.Authors, work?.Series, work?.Language, work?.PublicationYear, work?.Publisher,
            work?.AlternateTitles, work?.SameLanguageTitles);
        // Re-derivation must see the same ruled-out set the caller saw, or it
        // reaches a different conclusion than the decision it is carrying out.
        // Exactly one candidate keeps the confirmed strict basis that permits
        // an unattended fetch; if a candidate ruled out by an earlier failed
        // attempt is still in the contest here, it wins that basis again and
        // the candidate actually being fetched is demoted to "low confidence",
        // refusing a fetch the retry loop had already decided on.
        var exclusions = Providers.ExternalCandidateExclusions.From(
            request.DeclinedCandidates, providerId, format.Id, exceptResultId: providerResultId);
        if (isAutomaticAcquisition && triageAuthorization is not null)
            exclusions = triageAuthorization.ApplyExclusions(requestId, requestFormatId, providerId, providerResultId, exclusions);

        // With the variant that found the candidate, re-run exactly that search. Without one (a review pick stored
        // before the key existed) run the base search and then walk the planned variants in order until the candidate
        // turns up. Either way the options are verified against the requested work, never the variant.
        IReadOnlyList<FulfillmentOption> externalOptions;
        FulfillmentOption? externalOption;
        try
        {
            var foundVariant = searchVariant ?? SearchVariantPlanner.BaseVariant(identity).Ref;
            externalOptions = await externalCandidateChecker.FindForProviderAsync(
                externalProvider, identity, format.MediaType, cancellationToken, exclusions, searchVariant,
                administratorInitiated, supervisedSearch);
            externalOption = FindOption(externalOptions, providerResultId);
            if (externalOption is null && searchVariant is null && !supervisedSearch)
            {
                foreach (var planned in SearchVariantPlanner.Plan(identity, format.MediaType).Skip(1))
                {
                    externalOptions = await externalCandidateChecker.FindForProviderAsync(
                        externalProvider, identity, format.MediaType, cancellationToken, exclusions, planned.Ref,
                        administratorInitiated);
                    externalOption = FindOption(externalOptions, providerResultId);
                    if (externalOption is not null)
                    {
                        foundVariant = planned.Ref;
                        break;
                    }
                }
            }

            if (isAutomaticAcquisition && partSet is null && externalOption is not null &&
                !CandidateConfidence.Allows(externalProvider.EffectiveConfidence(format.MediaType), CandidateConfidence.Classify(externalOption)))
            {
                // A pool-level decision may depend on other variants. Rebuild that evidence
                // with the same deduplication, rather than treating one repeated query as the pool.
                var pool = new ExternalCandidatePool(format.MediaType);
                if (foundVariant.Kind == SearchVariantKind.AiSuggestion) pool.Merge(externalOptions, foundVariant);
                foreach (var planned in SearchVariantPlanner.Plan(identity, format.MediaType))
                    pool.Merge(planned.Ref == foundVariant ? externalOptions :
                        await externalCandidateChecker.SearchVariantAsync(
                            externalProvider, identity, format.MediaType, planned, cancellationToken,
                            administratorInitiated), planned.Ref);
                externalOptions = ExternalCandidateAvailabilityChecker.SelectOneStrictCandidate(pool.Options, format.MediaType, exclusions);
                externalOption = FindOption(externalOptions, providerResultId);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return ManualImportResult.Invalid($"The provider could not be reached: {exception.Message}")
                with { SourceFailed = true };
        }

        if (externalOption is null)
        {
            return ManualImportResult.Invalid("The provider did not return this copy in its latest results. Search again and choose a current result.")
                with { SearchAgain = true };
        }

        // The source said this copy may not be acquired at all. Checked against the freshly derived option, so it holds
        // for every route here (an administrator, an automatic pass, a requester answer) whatever a page offered or
        // disabled, and it precedes the approval rule below because approval cannot clear a block. Nothing has been
        // saved or sent to the provider at this point. The source still enforces its own policy; this only refuses to ask.
        if (CandidatePolicy.IsBlocked(externalOption))
        {
            return ManualImportResult.PolicyBlocked(CandidatePolicy.BlockedMessage(externalOption));
        }

        // The last gate for every route here: no automatic pass, requester answer or confirmation of a match or
        // release concern starts a copy that only an administrator may approve.
        if (externalOption.RequiresApproval && !administratorInitiated)
        {
            return ManualImportResult.Invalid(
                "That copy needs an administrator's approval, so only an administrator can request it.");
        }

        if (confirmLowConfidenceMatch && format.AcceptedVariantKind is { } acceptedKind)
        {
            var freshTitle = string.IsNullOrWhiteSpace(externalOption.Title) ? work?.Title ?? string.Empty : externalOption.Title;
            if (AcquisitionQuestionPolicy.KindOf(identity, externalOption, externalProvider.EffectiveConfidence(format.MediaType)) != acceptedKind ||
                acceptedKind == AcquisitionQuestionKind.OtherLanguageOnly &&
                    (string.IsNullOrWhiteSpace(externalOption.Language) || !LanguageAcceptance.IsAcceptedOrUnspecified(externalOption.Language, format.AcceptedLanguage)) ||
                !string.Equals(format.AcceptedVariantDetail, freshTitle[..Math.Min(freshTitle.Length, 256)], StringComparison.Ordinal))
                return ManualImportResult.Invalid("That copy no longer matches the variant you accepted. It needs a new review.");
        }

        // A part of an automatic set is only ever fetched as one member of a
        // complete set that is re-derived here from the provider's own fresh
        // answer. The caller's member list is a claim, not an authorization:
        // the set must still be the same complete, compatible, strictly
        // matched set, and this result must be exactly the part it names.
        if (partSet is not null)
        {
            var selection = format.MediaType == RequestMediaType.Audiobook
                ? AudiobookPartSetSelector.TrySelect(externalOptions, externalProvider.EffectiveConfidence(format.MediaType))
                : null;
            if (selection is null ||
                selection.Total != partSet.Total ||
                !selection.HasSameMembers(partSet.MemberResultIds) ||
                partSet.Number < 1 || partSet.Number > selection.Total ||
                !string.Equals(selection.Parts[partSet.Number - 1].ProviderResultId, providerResultId, StringComparison.Ordinal))
            {
                return ManualImportResult.Invalid(
                    "That audiobook part is no longer part of one complete set from this provider.");
            }
        }

        // (A validated set member is exempt: the selector above already required
        // each part to carry strict or strong-author support.)
        var needsIdentityConfirmation = externalOption.MatchBasis is not
            (BookMatchBasis.Identifier or BookMatchBasis.StrictTitleAuthor or BookMatchBasis.StrictTitle);
        if (triageAuthorization is not null && (!isAutomaticAcquisition ||
            !triageAuthorization.IsCurrentFor(requestId, requestFormatId, externalOption, externalProvider.EffectiveConfidence(format.MediaType))))
            return ManualImportResult.LowConfidenceMatchConfirmationRequired();
        if (isAutomaticAcquisition && partSet is null)
        {
            var level = externalProvider.EffectiveConfidence(format.MediaType);
            var allowed = CandidateConfidence.Allows(level, CandidateConfidence.Classify(externalOption));
            allowed |= triageAuthorization?.AllowsAuthorVariant(requestId, requestFormatId, externalOption, level) == true &&
                SemanticAssessment.CandidateTriageRules.CanAuthorVariantLead(externalOption, externalOptions, level);
            if (!allowed)
            {
                // Re-prove pool-level confidence from fresh source evidence. The caller's
                // selected id alone cannot approve changed titles, authors or conditions.
                var sameWork = SameWorkCandidateSelector.TrySelect(
                    externalOptions.Where(option => !exclusions.Excludes(option)).ToArray(), identity, format.MediaType, level);
                allowed = sameWork is not null && CandidateConfidence.Allows(level, sameWork.Tier) &&
                    string.Equals(sameWork.Winner.ProviderResultId, providerResultId, StringComparison.Ordinal);
            }
            needsIdentityConfirmation = !allowed;
        }
        if (partSet is null &&
            needsIdentityConfirmation &&
            !confirmLowConfidenceMatch)
        {
            return ManualImportResult.LowConfidenceMatchConfirmationRequired();
        }

        // Independent of match confidence -- a verified identifier match can
        // still point at the wrong release (a collection, a sample, an
        // abridged edition). Checked separately so the message tells the
        // admin what's actually wrong rather than reusing the identity-match
        // explanation for an unrelated concern.
        if (externalOption.RequiresReleaseConfirmation && !confirmLowConfidenceMatch && partSet is null &&
            !(allowDownloadTimeDrmValidation && IsUnknownDrmOnlyConcern(externalOption)))
        {
            return ManualImportResult.ReleaseConfirmationRequired(externalOption.ReleaseConcern);
        }

        var apiKey = externalProvider.HasApiKey
            ? protector.Unprotect(
                ExternalProviderSecretPurposes.ApiKey, externalProvider.ProtectedApiKey!, externalProvider.ApiKeyFormatVersion)
            : null;

        // Protocol v2 (docs/04-external-provider-http-protocol.md §8): submit
        // and return immediately with a durable job, rather than blocking
        // this request on however long the provider's acquisition actually
        // takes. AcquisitionJobPollingService drives the job to completion
        // and stages it once the provider reports "completed".
        if (ExternalCandidateAvailabilityChecker.IsKnownAcquireUnavailable(externalProvider))
        {
            return ManualImportResult.Invalid(
                $"{externalProvider.DisplayName}'s acquire capability was last reported unavailable " +
                $"(checked {externalProvider.LastTestedAtUtc:u}), even though search found this candidate. " +
                "Re-test the provider in Admin → External Providers, or wait for its next scheduled recheck.");
        }

        // Automatic fulfillment and an administrator can both pass the source
        // checks before either has saved a job. Reserve this format across
        // request scopes before creating a new idempotency key or submitting.
        using var reservation = await ExternalSubmissionLock.AcquireAsync(format.Id, cancellationToken);
        var activeJobs = await providerAcquisitionJobs.ListActiveForFormatSnapshotAsync(format.Id, cancellationToken);
        var fingerprint = externalOption.ReleaseFingerprint;
        var existingJob = activeJobs.FirstOrDefault(active =>
            active.ExternalProviderId == externalProvider.Id &&
            active.CandidateReference == externalOption.ProviderResultId &&
            active.CandidateRevision == externalOption.CandidateRevision &&
            active.CandidateFingerprint == fingerprint &&
            active.PartSetId == partSet?.SetId && active.PartNumber == partSet?.Number);
        if (existingJob is not null)
            return ManualImportResult.AcquisitionInProgress(existingJob.Id);

        // Asking again for a copy that still waits to be approved returns that job, even if the source has since revised
        // its listing: nothing is approved yet, and what gets approved is the offer the job states at that moment.
        if (externalOption.RequiresApproval && partSet is null &&
            activeJobs.FirstOrDefault(active =>
                active.ExternalProviderId == externalProvider.Id &&
                active.CandidateReference == externalOption.ProviderResultId &&
                active.FormatHold == ProviderJobFormatHold.None && !active.IsWithdrawalPending &&
                active.LifecycleState is ProviderAcquisitionJobLifecycleState.Waiting
                    or ProviderAcquisitionJobLifecycleState.Queued &&
                active.InteractionType is null or "approval") is { } awaitingApproval)
        {
            return ManualImportResult.AcquisitionInProgress(awaitingApproval.Id);
        }

        // Check again just before submission. The acknowledgement never authorizes a later unresolved withdrawal.
        var currentCompeting = await EvaluateCompetingCopyAsync(
            activeJobs, providerId, providerResultId: null, verifyApproval: canOverrideApproval, probeUnheld: canOverrideApproval,
            cancellationToken);
        if (CompetingCopyRefusal(currentCompeting, administratorInitiated, canOverrideApproval) is { } blockedSubmission)
        {
            return blockedSubmission;
        }

        // An upgrade deliberately fetches a second copy of a format that is already delivered; nothing else may.
        if (partSet is null && !allowAdditionalCopy && await requests.HasAcquiredArtifactAsync(format.Id, cancellationToken))
            return ManualImportResult.Invalid("A copy for that format has already been received and is being checked or is available.");

        // Different numbered members of this same validated set may run
        // together. A competing copy or another set must wait for current work.
        // A job waiting on a person must still allow another source to help.
        if (activeJobs.FirstOrDefault(active => active.LifecycleState != ProviderAcquisitionJobLifecycleState.Waiting &&
                (partSet is null || active.PartSetId != partSet.SetId ||
                 active.ExternalProviderId != externalProvider.Id || active.PartNumber == partSet.Number)) is { } blocking)
            return ManualImportResult.Invalid("Family Librarian is still tracking an earlier acquisition for this format. Open it to see its status and recovery options.")
                with { BlockingJobId = blocking.Id };

        if (!await admission.TryResumeAsync(format, cancellationToken))
        {
            return ManualImportResult.Deferred(NoCapacityMessage);
        }

        await AuditCompetingApprovalAsync(currentCompeting, requestId, format.Id, providerId, cancellationToken);

        var idempotencyKey = Guid.NewGuid().ToString("N");
        var acquireRequestId = Guid.NewGuid();
        // Decided once, saved with the intent before anything is sent, and repeated on every retry of this request.
        var withdrawalOptIn = ProviderInteractionFeatures.SupportsAcquireWithdrawal(externalProvider);
        var persistentOptIn = withdrawalOptIn && !string.IsNullOrWhiteSpace(externalOption.CandidateRevision) &&
            ProviderInteractionFeatures.SupportsPersistentApproval(externalProvider);
        var acquireRequest = new ExternalAcquireRequest(
            acquireRequestId, externalOption.ProviderResultId, externalOption.CandidateRevision, externalOption.AcquireToken,
            format.MediaType, withdrawalOptIn, persistentOptIn);
        var now = clock.UtcNow;
        var job = new ProviderAcquisitionJob(
            request.Id,
            format.Id,
            externalProvider.Id,
            externalProvider.ProviderId,
            externalProvider.CachedInstanceId,
            idempotencyKey,
            externalOption.ProviderResultId,
            externalOption.CandidateRevision,
            externalOption.AcquireToken,
            now,
            acquireRequestId,
            isAutomaticAcquisition,
            fingerprint,
            // Only these deterministic bases preconfirm source identity.
            // A governed AI author variant can reach this point without one,
            // so its downloaded author's identity must still be verified.
            // A manual acquisition without one needed a librarian's explicit
            // low-confidence confirmation above.
            // A part of a set is matched on its release name alone, so its
            // identity is never treated as already confirmed: the downloaded
            // file's own tags have to say it is the requested book.
            identityPreConfirmed: partSet is null && externalOption.MatchBasis
                is BookMatchBasis.Identifier or BookMatchBasis.StrictTitleAuthor or BookMatchBasis.StrictTitle,
            acquireWithdrawalOptIn: withdrawalOptIn,
            persistentApprovalOptIn: persistentOptIn);
        if (partSet is not null)
        {
            job.AssignToPartSet(partSet.SetId, partSet.Number, partSet.Total);
        }

        job.RecordReviewedRelease(ProviderCopyRelease.From(externalOption, now).Serialize());

        if (isAutomaticAcquisition && partSet is null && peerSizeEvidence is { } peers)
            job.SetPeerSizeEvidence(peers.MedianSizeBytes, peers.Count);

        // Recovery can see the row as soon as it is saved. Hold its submission
        // reservation through the provider response and final save as well.
        using var submissionReservation = await ProviderAcquisitionSubmissionLock.AcquireAsync(job.Id, cancellationToken);
        providerAcquisitionJobs.Add(job);
        await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);

        // Persist the stable request ID and idempotency key before POST. If the
        // host stops after the provider accepts but before FL receives a reply,
        // the poller can safely replay the same request after restart.
        ExternalProviderAcquireSubmission submission;
        try
        {
            submission = await externalProviderClient.SubmitAcquireAsync(
                externalProvider.BaseUrl, apiKey, acquireRequest, idempotencyKey, cancellationToken);
        }
        catch (ExternalProviderSubmissionConflictException exception)
        {
            job.RecordFailure("IDEMPOTENCY_CONFLICT", exception.Message, false, null, null, clock.UtcNow);
            await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);
            return ManualImportResult.Invalid("The provider could not confirm the original acquisition request. Review provider activity before retrying.");
        }
        catch (ExternalProviderProtocolException exception)
        {
            job.RecordFailure("PROVIDER_PROTOCOL_ERROR", exception.Message, false, null, null, clock.UtcNow);
            await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);
            return ManualImportResult.Invalid("The provider sent an invalid response. Review provider activity before retrying.");
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException or TaskCanceledException)
        {
            job.Reschedule(now.AddSeconds(30), clock.UtcNow);
            await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);
            return ManualImportResult.AcquisitionInProgress(job.Id);
        }

        if (submission.Outcome == ProviderAcquireOutcome.CandidateChanged)
        {
            job.RecordFailure("CANDIDATE_CHANGED", "That candidate has changed upstream since it was found.",
                false, null, null, clock.UtcNow);
            await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);
            return ManualImportResult.Invalid(
                "That candidate has changed upstream. Search again for a fresh result.");
        }

        if (submission.Outcome == ProviderAcquireOutcome.PolicyBlocked)
        {
            // The source's own policy refused this exact copy and created no job. The intent saved a moment ago is
            // settled here, or the poller would replay a submission that can never be accepted: cancelled, so it is not
            // polled and holds nothing, and coded as a policy decision rather than a failed download.
            var reason = CandidatePolicy.BlockedMessage(submission.RefusalMessage);
            job.Cancel(reason, clock.UtcNow, CandidatePolicy.ErrorCode);
            await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);
            return ManualImportResult.PolicyBlocked(reason);
        }

        job.RecordSubmission(
            submission.JobId!,
            submission.State!.Value,
            now.AddSeconds(submission.PollAfterSeconds ?? 2),
            now);

        await providerAcquisitionJobs.SaveChangesAsync(cancellationToken);

        return ManualImportResult.AcquisitionInProgress(job.Id);
    }

    private static bool IsUnknownDrmOnlyConcern(FulfillmentOption option) =>
        option.DrmStatus == "unknown" &&
        string.Equals(
            option.ReleaseConcern,
            ExternalReleasePolicy.UnknownDrmConfirmationReason,
            StringComparison.Ordinal);

    internal async Task<bool> HasCompetingApprovalAsync(
        Guid requestFormatId, string providerId, string providerResultId, CancellationToken cancellationToken) =>
        await FindCompetingCopyAsync(requestFormatId, providerId, providerResultId, verifyApproval: false, cancellationToken)
            != CompetingCopyState.None;

    private async Task<CompetingCopyState> FindCompetingCopyAsync(
        Guid formatId, string providerId, string providerResultId, bool verifyApproval, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProviderAcquisitionJob> activeJobs;
        using (await ExternalSubmissionLock.AcquireAsync(formatId, cancellationToken))
        {
            activeJobs = await providerAcquisitionJobs.ListActiveForFormatSnapshotAsync(formatId, cancellationToken);
        }

        return await EvaluateCompetingCopyAsync(
            activeJobs, providerId, providerResultId, verifyApproval, probeUnheld: true, cancellationToken);
    }

    private async Task<CompetingCopyState> EvaluateCompetingCopyAsync(
        IReadOnlyList<ProviderAcquisitionJob> activeJobs, string providerId, string? providerResultId,
        bool verifyApproval, bool probeUnheld, CancellationToken cancellationToken)
    {
        if (activeJobs.Any(job => job.IsWithdrawalPending || job.FormatHold == ProviderJobFormatHold.Unconfirmed))
        {
            return CompetingCopyState.Unresolved;
        }

        var result = CompetingCopyState.None;
        foreach (var job in activeJobs.Where(job => !(string.Equals(job.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(job.CandidateReference, providerResultId, StringComparison.Ordinal))))
        {
            var held = job.HoldsFormat(clock.UtcNow);
            if (job.LifecycleState != ProviderAcquisitionJobLifecycleState.Waiting || job.ProviderJobId is null)
            {
                if (held) return CompetingCopyState.Unresolved;
                continue;
            }

            if (held && !verifyApproval)
            {
                return CompetingCopyState.WaitingApproval;
            }

            if (!held && !probeUnheld) continue;

            var provider = await externalProviders.FindAsync(job.ExternalProviderId, cancellationToken);
            if (provider is null || !held && !ProviderInteractionFeatures.SupportsApprovalControl(provider))
            {
                if (held) return CompetingCopyState.Unresolved;
                continue;
            }

            try
            {
                var apiKey = provider.HasApiKey
                    ? protector.Unprotect(
                        ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
                    : null;
                var status = await externalProviderClient.GetAcquireStatusAsync(
                    provider.BaseUrl, apiKey, job.ProviderJobId!, cancellationToken);
                if (status.State == ProviderAcquisitionJobLifecycleState.Waiting &&
                    status.Authorization?.State == ProviderAuthorizationState.Active &&
                    ProviderFormatHolds.WouldHold(status, clock.UtcNow))
                {
                    result = CompetingCopyState.WaitingApproval;
                }
                else if (held || status.Authorization?.State is ProviderAuthorizationState.Uncertain or ProviderAuthorizationState.Submitted ||
                         ProviderFormatHolds.WouldHold(status, clock.UtcNow))
                {
                    return CompetingCopyState.Unresolved;
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                exception is HttpRequestException or OperationCanceledException or ExternalProviderProtocolException
                    or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException
                    or InvalidOperationException or NotSupportedException or TimeoutException)
            {
                // Without a saved hold this is an opportunistic read. An existing hold needs fresh evidence to override.
                if (held) return CompetingCopyState.Unresolved;
            }
        }

        return result;
    }

    private static ManualImportResult? CompetingCopyRefusal(
        CompetingCopyState state, bool administratorInitiated, bool canOverrideApproval) => state switch
    {
        CompetingCopyState.Unresolved => ManualImportResult.Deferred(
            "The source must confirm the outcome of another copy before you can start a download for this format."),
        CompetingCopyState.WaitingApproval when !administratorInitiated => ManualImportResult.Deferred(ProviderFormatHolds.HeldMessage),
        CompetingCopyState.WaitingApproval when !canOverrideApproval => ManualImportResult.CompetingDownloadAcknowledgementRequired(),
        _ => null
    };

    private Task AuditCompetingApprovalAsync(
        CompetingCopyState state, Guid requestId, Guid requestFormatId, string providerId, CancellationToken cancellationToken) =>
        state == CompetingCopyState.WaitingApproval
            ? audit.WriteAsync(AuditActions.ProviderApprovalHoldOverridden, AuditSubjectTypes.ProviderInteraction,
                requestFormatId.ToString(), new { RequestId = requestId, RequestFormatId = requestFormatId, ProviderId = providerId },
                cancellationToken)
            : Task.CompletedTask;

    private enum CompetingCopyState { None, WaitingApproval, Unresolved }

    private static FulfillmentOption? FindOption(IReadOnlyList<FulfillmentOption> options, string providerResultId) =>
        options.FirstOrDefault(option => string.Equals(option.ProviderResultId, providerResultId, StringComparison.Ordinal));
}
