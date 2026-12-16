namespace FamilyLibrarian.Domain.Acquisition;

/// <summary>
/// Durable tracking for one in-flight external-provider acquisition —
/// protocol v2's <c>state</c>/<c>phase</c>/outputs job model
/// (<c>docs/04-external-provider-http-protocol.md</c> §8). Created the
/// moment Family Librarian submits <c>POST /acquire</c>, long before any
/// file exists; <see cref="AcquisitionJob"/> remains the separate, post-hoc
/// audit record created only once bytes are actually staged — this type is
/// upstream plumbing for durably tracking the remote job itself, including
/// across a Family Librarian restart, not a replacement for that audit trail.
/// </summary>
public sealed class ProviderAcquisitionJob
{
    private readonly List<ProviderAcquisitionJobOutput> _outputs = [];

    private ProviderAcquisitionJob()
    {
    }

    public ProviderAcquisitionJob(
        Guid requestId,
        Guid requestFormatId,
        Guid externalProviderId,
        string providerId,
        string? providerInstanceId,
        string idempotencyKey,
        string candidateReference,
        string? candidateRevision,
        string? acquireToken,
        DateTimeOffset createdAtUtc,
        Guid? acquireRequestId = null,
        bool isAutomaticAcquisition = false,
        string? candidateFingerprint = null,
        bool identityPreConfirmed = false,
        bool acquireWithdrawalOptIn = false,
        bool persistentApprovalOptIn = false)
    {
        if (requestId == Guid.Empty)
        {
            throw new ArgumentException("A request ID is required.", nameof(requestId));
        }

        if (requestFormatId == Guid.Empty)
        {
            throw new ArgumentException("A request format ID is required.", nameof(requestFormatId));
        }

        if (externalProviderId == Guid.Empty)
        {
            throw new ArgumentException("An external provider ID is required.", nameof(externalProviderId));
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new ArgumentException("An idempotency key is required.", nameof(idempotencyKey));
        }

        if (string.IsNullOrWhiteSpace(candidateReference))
        {
            throw new ArgumentException("A candidate reference is required.", nameof(candidateReference));
        }

        Id = Guid.NewGuid();
        RequestId = requestId;
        RequestFormatId = requestFormatId;
        ExternalProviderId = externalProviderId;
        ProviderId = providerId.Trim();
        ProviderInstanceId = string.IsNullOrWhiteSpace(providerInstanceId) ? null : providerInstanceId.Trim();
        IdempotencyKey = idempotencyKey.Trim();
        CandidateReference = candidateReference.Trim();
        CandidateRevision = string.IsNullOrWhiteSpace(candidateRevision) ? null : candidateRevision.Trim();
        AcquireToken = acquireToken;
        AcquireRequestId = acquireRequestId is { } id && id != Guid.Empty ? id : Guid.NewGuid();
        IsAutomaticAcquisition = isAutomaticAcquisition;
        CandidateFingerprint = string.IsNullOrWhiteSpace(candidateFingerprint) ? null : candidateFingerprint;
        IdentityPreConfirmed = identityPreConfirmed;
        AcquireWithdrawalOptIn = acquireWithdrawalOptIn;
        if (persistentApprovalOptIn && (!acquireWithdrawalOptIn || CandidateRevision is null))
        {
            throw new ArgumentException(
                "A persistent approval needs withdrawal support and an exact candidate revision.", nameof(persistentApprovalOptIn));
        }

        PersistentApprovalOptIn = persistentApprovalOptIn;
        LifecycleState = ProviderAcquisitionJobLifecycleTransitions.InitialState;
        // Poll immediately — the caller submits and the poller picks it up
        // on its very next pass rather than waiting a full interval.
        NextPollAtUtc = createdAtUtc;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid RequestId { get; private set; }

    public Guid RequestFormatId { get; private set; }

    public Guid ExternalProviderId { get; private set; }

    /// <summary>Snapshotted at submit time so a later provider-container swap (a changed <c>instanceId</c>) is detectable.</summary>
    public string ProviderId { get; private set; } = null!;

    public string? ProviderInstanceId { get; private set; }

    public string IdempotencyKey { get; private set; } = null!;

    /// <summary>
    /// Whether the original <c>POST /acquire</c> (and every retry of it) announced <c>acquire-withdrawal</c>, saved with the
    /// intent before anything was sent. Only a submission that opted in leaves the provider a receipt of which job accepted
    /// the key, so only then can a later "no job" answer prove that nothing was accepted. A legacy submission, and every
    /// row from before this existed, is false: its absence of a job proves nothing.
    /// </summary>
    public bool AcquireWithdrawalOptIn { get; private set; }

    /// <summary>
    /// Whether the original <c>POST /acquire</c> also announced <c>persistent-approval</c>, saved with the intent and
    /// repeated on every retry. It says what was asked for, never what was granted: the terms in force are the profile
    /// the provider reports for the job.
    /// </summary>
    public bool PersistentApprovalOptIn { get; private set; }

    /// <summary>The provider's own job id, set once <c>POST /acquire</c> is accepted.</summary>
    public string? ProviderJobId { get; private set; }

    /// <summary>Local acquisition created from this provider job's complete output set.</summary>
    public Guid? LocalAcquisitionJobId { get; private set; }

    public string CandidateReference { get; private set; } = null!;

    public string? CandidateRevision { get; private set; }

    public string? AcquireToken { get; private set; }

    public Guid AcquireRequestId { get; private set; }

    public bool IsAutomaticAcquisition { get; private set; }

    /// <summary>
    /// Hash of the submitted release's normalized name and size, carried so a
    /// later failure of this job can rule out an identical re-posting without
    /// needing the original search result again.
    /// </summary>
    public string? CandidateFingerprint { get; private set; }

    /// <summary>
    /// Carries the submitting candidate's confirmed-identity state across
    /// this job's async gap, so the <see cref="MediaAsset"/> created once it
    /// completes can be marked the same way -- see
    /// <see cref="MediaAsset.IdentityPreConfirmed"/> for why this matters.
    /// </summary>
    public bool IdentityPreConfirmed { get; private set; }

    /// <summary>
    /// What the administrator was shown about the release when they asked for a copy that needs approval, kept so the
    /// same description follows the copy to delivery even after a later search no longer lists it. Null for every other
    /// job and for jobs from before it was recorded. Never holds a link.
    /// </summary>
    public string? ReviewedReleaseJson { get; private set; }

    /// <summary>Records the reviewed release once, before the job is first saved.</summary>
    public void RecordReviewedRelease(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        ReviewedReleaseJson ??= json;
    }

    public long? PeerMedianSizeBytes { get; private set; }

    public int? PeerCount { get; private set; }

    /// <summary>Snapshots evidence from other reviewable releases; never an acquisition or hold decision.</summary>
    public void SetPeerSizeEvidence(long medianSizeBytes, int peerCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(medianSizeBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(peerCount, 3);
        if (!IsAutomaticAcquisition) throw new InvalidOperationException("Peer evidence belongs to automatic acquisitions.");
        PeerMedianSizeBytes = medianSizeBytes;
        PeerCount = peerCount;
    }

    /// <summary>
    /// When this job fetches one numbered part of a complete audiobook set,
    /// the set's id; every member job shares it. Null for an ordinary job.
    /// The set has no row of its own -- membership is just these three
    /// columns, so it is as restart-safe as the jobs themselves.
    /// </summary>
    public Guid? PartSetId { get; private set; }

    /// <summary>This job's 1-based part number within <see cref="PartSetId"/>.</summary>
    public int? PartNumber { get; private set; }

    /// <summary>How many parts make up the complete set.</summary>
    public int? PartTotal { get; private set; }

    public bool IsPartSetMember => PartSetId is not null;

    /// <summary>
    /// Marks this (not yet submitted) job as one numbered part of a set.
    /// </summary>
    public void AssignToPartSet(Guid setId, int number, int total)
    {
        if (setId == Guid.Empty)
        {
            throw new ArgumentException("A part set id is required.", nameof(setId));
        }

        if (total < 2 || number < 1 || number > total)
        {
            throw new ArgumentOutOfRangeException(
                nameof(number), $"Part {number} of {total} is not a valid position in a numbered set.");
        }

        PartSetId = setId;
        PartNumber = number;
        PartTotal = total;
    }

    public ProviderAcquisitionJobLifecycleState LifecycleState { get; private set; }

    /// <summary>Open string — never validated against a closed vocabulary (protocol v2 §8).</summary>
    public string? Phase { get; private set; }

    public string? InteractionType { get; private set; }

    /// <summary>
    /// Waiting for an administrator's approval, or approved and waiting for a condition (docs/04 §8c). Such a job is
    /// never a verification step: it is not offered the "verify now" or fallback actions or alerts, and nothing but an
    /// administrator's own approval in the application moves it on.
    /// </summary>
    public bool IsApprovalFlow => InteractionType is "approval" or "external-action";

    public string? InteractionMessage { get; private set; }

    public DateTimeOffset? InteractionExpiresAtUtc { get; private set; }

    public bool? InteractionResumeSupported { get; private set; }

    /// <summary>
    /// Legacy protocol-v2 interaction URL storage. Family Librarian no longer
    /// persists this value: a provider's control URL must never flow into a
    /// requester projection, and the forthcoming broker will use a dedicated
    /// server-only interaction record instead.
    /// </summary>
    public string? InteractionActionUrl { get; private set; }

    /// <summary>
    /// When an administrator most recently asked the provider to prepare a
    /// verification session (protocol v2 §8 <c>interaction/start</c>). Lets
    /// the admin queue offer "open remote view" after a page reload, instead
    /// of only within the single browser tab that clicked Start. Cleared
    /// whenever the job leaves <see cref="ProviderAcquisitionJobLifecycleState.Waiting"/>.
    /// </summary>
    public DateTimeOffset? InteractionViewSessionStartedAtUtc { get; private set; }

    public double? ProgressPercent { get; private set; }

    public long? ProgressBytesCompleted { get; private set; }

    public long? ProgressBytesTotal { get; private set; }

    public string? ProgressMessage { get; private set; }

    public string? ErrorCode { get; private set; }

    public string? ErrorMessage { get; private set; }

    public bool? ErrorRetryable { get; private set; }

    public int? ErrorRetryAfterSeconds { get; private set; }

    /// <summary>Opaque provider-reported error detail, never parsed as trusted fact.</summary>
    public string? ErrorDetailsJson { get; private set; }

    public DateTimeOffset? RetentionExpiresAtUtc { get; private set; }

    /// <summary>
    /// When the background poller should next check this job — driven by the
    /// provider's own <c>Retry-After</c>/<c>pollAfterSeconds</c> hint. Terminal
    /// jobs (<see cref="ProviderAcquisitionJobLifecycleState.Completed"/>/
    /// <see cref="ProviderAcquisitionJobLifecycleState.Failed"/>/
    /// <see cref="ProviderAcquisitionJobLifecycleState.Cancelled"/>) clear this
    /// to <c>null</c> so they drop out of the poller's due-work query.
    /// </summary>
    public DateTimeOffset? NextPollAtUtc { get; private set; }

    /// <summary>Namespaced, provider-specific data (protocol v2 §11) — inert, never used for matching/trust decisions.</summary>
    public string? ExtensionsJson { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    /// <summary>
    /// When the job most recently entered <see cref="ProviderAcquisitionJobLifecycleState.Waiting"/>.
    /// Cleared when it leaves. Drives HUMAN-ACQ-1's send-delay/quiescence checks
    /// (<c>.ai_docs/human-acq-1-matrix-authorize-plan.md</c> §1a) — written only
    /// by <see cref="ApplyState"/>, the same writer as the poller's other saves,
    /// so it never conflicts with the poller's <c>xmin</c> concurrency check.
    /// </summary>
    public DateTimeOffset? WaitingSinceUtc { get; private set; }

    /// <summary>When the job most recently left <see cref="ProviderAcquisitionJobLifecycleState.Waiting"/>.</summary>
    public DateTimeOffset? LeftWaitingAtUtc { get; private set; }

    /// <summary>The total length of the waits that have ended. A wait still going on is not included.</summary>
    public TimeSpan AccumulatedWaiting { get; private set; }

    /// <summary>When the job was first running, or null if it never has been.</summary>
    public DateTimeOffset? FirstRanAtUtc { get; private set; }

    /// <summary>
    /// The job's age without the time it spent waiting on a person, which is not the provider's to answer for.
    /// </summary>
    public TimeSpan ActiveAge(DateTimeOffset atUtc)
    {
        var waited = AccumulatedWaiting;
        if (LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting && WaitingSinceUtc is { } since && atUtc > since)
        {
            waited += atUtc - since;
        }

        return atUtc - CreatedAtUtc - waited;
    }

    /// <summary>
    /// Whether, and how, an approval of this job keeps other automatic downloads of its requested format waiting. Kept
    /// apart from the interaction and status fields, which several local steps rewrite, and cleared when the job ends.
    /// </summary>
    public ProviderJobFormatHold FormatHold { get; private set; }

    /// <summary>When an <see cref="ProviderJobFormatHold.Approved"/> hold lapses; null when the provider stated none.</summary>
    public DateTimeOffset? FormatHoldExpiresAtUtc { get; private set; }

    /// <summary>
    /// Whether Family Librarian has durably withdrawn its demand for this job's format, and how that ended. Kept apart
    /// from the lifecycle state on purpose: the job stays exactly as the provider last reported it (and keeps holding
    /// its format) until the provider confirms the outcome, so a cancellation that was only requested, or timed out,
    /// never reads as one that happened.
    /// </summary>
    public ProviderJobWithdrawalState WithdrawalState { get; private set; }

    public ProviderJobWithdrawalReason? WithdrawalReason { get; private set; }

    public DateTimeOffset? WithdrawalRequestedAtUtc { get; private set; }

    public DateTimeOffset? WithdrawalSettledAtUtc { get; private set; }

    /// <summary>How many times the provider has been asked to stop this job for the withdrawal.</summary>
    public int WithdrawalAttempts { get; private set; }

    public DateTimeOffset? WithdrawalLastAttemptAtUtc { get; private set; }

    /// <summary>
    /// What the provider last reported when the withdrawal was worked on, as short plain text for an administrator and
    /// for resolving an uncertain add later. Never provider-supplied prose.
    /// </summary>
    public string? WithdrawalEvidence { get; private set; }

    public bool IsWithdrawalPending => WithdrawalState == ProviderJobWithdrawalState.Pending;

    public bool CanCancelAutomaticDownload =>
        IsAutomaticAcquisition && ProviderJobId is not null && LocalAcquisitionJobId is null &&
        !IsPartSetMember && FormatHold == ProviderJobFormatHold.None && WithdrawalState == ProviderJobWithdrawalState.None &&
        LifecycleState is ProviderAcquisitionJobLifecycleState.Queued or ProviderAcquisitionJobLifecycleState.Running;

    /// <summary>The provider named this job in response to withdrawal by idempotency key.</summary>
    public bool WithdrawalReceiptRecovered { get; private set; }

    public bool IsWithdrawalRecoveryPending => IsWithdrawalPending && (ProviderJobId is null || WithdrawalReceiptRecovered);

    public bool HoldsFormatDuringWithdrawal => IsWithdrawalPending &&
        (IsWithdrawalRecoveryPending || FormatHold != ProviderJobFormatHold.None ||
         WithdrawalReason == ProviderJobWithdrawalReason.AdministratorCancelled);

    public uint Version { get; private set; }

    public IReadOnlyCollection<ProviderAcquisitionJobOutput> Outputs => _outputs;

    /// <summary>
    /// An approved hold lapses at its expiry, so an unreachable provider cannot hold a format for ever. An unconfirmed
    /// one does not: the download may have started. Nor does an approved one once its withdrawal is pending, because
    /// time passing does not say whether the add happened; the withdrawal has to be settled first.
    /// </summary>
    public bool HoldsFormat(DateTimeOffset atUtc) =>
        !IsTerminal(LifecycleState) &&
        (HoldsFormatDuringWithdrawal || FormatHold == ProviderJobFormatHold.Unconfirmed ||
         FormatHold == ProviderJobFormatHold.Approved &&
         (FormatHoldExpiresAtUtc is null || FormatHoldExpiresAtUtc > atUtc));

    /// <summary>
    /// Whether the provider says an approval it holds cannot proceed yet. Kept so the request lists can tell an approval
    /// that needs an administrator from one that is only waiting, without asking the provider.
    /// </summary>
    public ProviderJobApprovalHold ApprovalHold { get; private set; }

    /// <summary>
    /// The account the provider's latest accepted status put this job in (docs/04 §8d): opaque, and only for showing
    /// that account's information beside the job. Null when the latest status named none.
    /// </summary>
    public string? ProviderAccountId { get; private set; }

    public void RecordProviderAccount(string? accountId, DateTimeOffset atUtc)
    {
        if (IsTerminal(LifecycleState) || string.Equals(ProviderAccountId, accountId, StringComparison.Ordinal))
        {
            return;
        }

        ProviderAccountId = accountId;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>Whether the source's latest status asked for a choice while offering none, as it does at an account limit.</summary>
    public bool ChoicesWithheld { get; private set; }

    public void RecordChoicesWithheld(bool withheld) => ChoicesWithheld = withheld;

    public void RecordApprovalHold(ProviderJobApprovalHold hold, DateTimeOffset atUtc)
    {
        if (IsTerminal(LifecycleState) || ApprovalHold == hold)
        {
            return;
        }

        ApprovalHold = hold;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>Records what the provider's latest report means for the hold. An ended job takes none.</summary>
    public void RecordFormatHold(ProviderJobFormatHold hold, DateTimeOffset? expiresAtUtc, DateTimeOffset atUtc)
    {
        if (IsTerminal(LifecycleState))
        {
            return;
        }

        FormatHold = hold;
        FormatHoldExpiresAtUtc = hold == ProviderJobFormatHold.None ? null : expiresAtUtc;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>Records the provider's initial acceptance of <c>POST /acquire</c>.</summary>
    public void RecordSubmission(
        string providerJobId, ProviderAcquisitionJobLifecycleState initialState, DateTimeOffset? nextPollAtUtc,
        DateTimeOffset atUtc)
    {
        if (string.IsNullOrWhiteSpace(providerJobId))
        {
            throw new ArgumentException("A provider job id is required.", nameof(providerJobId));
        }

        if (ProviderJobId is { } existingJobId && !string.Equals(existingJobId, providerJobId.Trim(), StringComparison.Ordinal))
            throw new InvalidOperationException("The provider returned a different job ID for an existing idempotency key.");

        ProviderJobId = providerJobId.Trim();
        // A remote terminal response still needs local processing: completed
        // outputs must be secured, and failed/cancelled jobs must record the
        // attempt and wake fulfillment. Keep the job nonterminal until that
        // processing commits, including when submission is an idempotent replay.
        ApplyState(IsTerminal(initialState)
            ? ProviderAcquisitionJobLifecycleState.Running
            : initialState, phase: null, atUtc);
        NextPollAtUtc = IsTerminal(initialState) ? atUtc : nextPollAtUtc ?? atUtc;
        UpdatedAtUtc = atUtc;
    }

    public void RecordRecoveredWithdrawalReceipt(string providerJobId, DateTimeOffset atUtc)
    {
        RequirePendingWithdrawal();
        if (ProviderJobId is not null)
        {
            throw new InvalidOperationException("This withdrawal already has a provider job ID.");
        }

        RecordSubmission(providerJobId, ProviderAcquisitionJobLifecycleState.Running, atUtc, atUtc);
        WithdrawalReceiptRecovered = true;
        if (FormatHold == ProviderJobFormatHold.Unconfirmed)
        {
            // Older versions stored the precaution here before they had a job ID. Only a named job can have
            // approval or status evidence. The recovery state now carries the precaution through the status read.
            RecordFormatHold(ProviderJobFormatHold.None, null, atUtc);
        }
    }

    public void Reschedule(DateTimeOffset nextPollAtUtc, DateTimeOffset atUtc)
    {
        if (IsTerminal(LifecycleState))
            throw new InvalidOperationException("A terminal provider job cannot be rescheduled.");
        NextPollAtUtc = nextPollAtUtc;
        UpdatedAtUtc = atUtc;
    }

    /// <exception cref="InvalidProviderAcquisitionJobTransitionException">
    /// The move is not in <see cref="ProviderAcquisitionJobLifecycleTransitions"/>.
    /// </exception>
    public void ApplyStatus(
        ProviderAcquisitionJobLifecycleState state,
        string? phase,
        string? interactionType,
        string? interactionMessage,
        DateTimeOffset? interactionExpiresAtUtc,
        bool? interactionResumeSupported,
        string? interactionActionUrl,
        double? progressPercent,
        long? progressBytesCompleted,
        long? progressBytesTotal,
        string? progressMessage,
        DateTimeOffset? nextPollAtUtc,
        DateTimeOffset atUtc)
    {
        ApplyState(state, phase, atUtc);

        InteractionType = interactionType;
        InteractionMessage = interactionMessage;
        InteractionExpiresAtUtc = interactionExpiresAtUtc;
        InteractionResumeSupported = interactionResumeSupported;
        // The v2 descriptor is accepted for compatibility, but is not kept.
        // It is neither a safe requester-facing link nor sufficient to grant a
        // browser access to a provider-side human-verification session.
        InteractionActionUrl = null;
        if (state != ProviderAcquisitionJobLifecycleState.Waiting)
        {
            InteractionViewSessionStartedAtUtc = null;
        }

        ProgressPercent = progressPercent;
        ProgressBytesCompleted = progressBytesCompleted;
        ProgressBytesTotal = progressBytesTotal;
        ProgressMessage = progressMessage;

        NextPollAtUtc = IsTerminal(state) ? null : nextPollAtUtc;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>
    /// Records a structured job failure (protocol v2 §8's <c>error</c>
    /// object) including the <c>CANDIDATE_CHANGED</c> case — the caller
    /// decides whether that specific code should trigger a re-search rather
    /// than treating the whole request as dead; this only records the
    /// terminal state.
    /// </summary>
    public void RecordFailure(
        string? errorCode, string? errorMessage, bool? retryable, int? retryAfterSeconds, string? detailsJson,
        DateTimeOffset atUtc)
    {
        ApplyState(ProviderAcquisitionJobLifecycleState.Failed, phase: null, atUtc);
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        ErrorRetryable = retryable;
        ErrorRetryAfterSeconds = retryAfterSeconds;
        ErrorDetailsJson = detailsJson;
        NextPollAtUtc = null;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>
    /// Stops tracking this job: by default because the audiobook set it belongs to has been abandoned (another part
    /// failed, or the set could not be fully started), or with another code, such as a format another copy already
    /// fulfilled. A job that already finished is left exactly as it is.
    /// </summary>
    public void Cancel(string reason, DateTimeOffset atUtc, string errorCode = "PART_SET_ABANDONED")
    {
        if (IsTerminal(LifecycleState))
        {
            return;
        }

        ApplyState(ProviderAcquisitionJobLifecycleState.Cancelled, phase: null, atUtc);
        ErrorCode = errorCode;
        ErrorMessage = reason.Length <= 1_024 ? reason : reason[..1_024];
        NextPollAtUtc = null;
        UpdatedAtUtc = atUtc;
    }

    public const int MaximumWithdrawalEvidenceLength = 300;

    /// <summary>
    /// Durably records that nothing needs this job any more. Idempotent: a job already withdrawn, or already ended, keeps
    /// the first answer. The job is made due at once so the background poller carries the withdrawal out; nothing about
    /// the job's lifecycle state or format hold changes here.
    /// </summary>
    /// <returns><see langword="true"/> when this call recorded the withdrawal.</returns>
    public bool RequestWithdrawal(ProviderJobWithdrawalReason reason, DateTimeOffset atUtc)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        if (IsTerminal(LifecycleState) || WithdrawalState != ProviderJobWithdrawalState.None)
        {
            return false;
        }

        WithdrawalState = ProviderJobWithdrawalState.Pending;
        WithdrawalReason = reason;
        WithdrawalRequestedAtUtc = atUtc;
        NextPollAtUtc = atUtc;
        UpdatedAtUtc = atUtc;
        return true;
    }

    /// <summary>Notes one pass at the withdrawal that did not settle it, and when the next is due.</summary>
    public void RecordWithdrawalAttempt(string evidence, DateTimeOffset nextAttemptAtUtc, DateTimeOffset atUtc)
    {
        if (WithdrawalState != ProviderJobWithdrawalState.Pending)
        {
            throw new InvalidOperationException("No withdrawal is pending for this job.");
        }

        WithdrawalAttempts++;
        WithdrawalLastAttemptAtUtc = atUtc;
        WithdrawalEvidence = BoundEvidence(evidence);
        NextPollAtUtc = nextAttemptAtUtc;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>Asks for the pending withdrawal to be worked on at once; an administrator's retry.</summary>
    public bool RetryWithdrawalNow(DateTimeOffset atUtc)
    {
        if (WithdrawalState != ProviderJobWithdrawalState.Pending)
        {
            return false;
        }

        NextPollAtUtc = atUtc;
        UpdatedAtUtc = atUtc;
        return true;
    }

    /// <summary>
    /// The provider reports the job ended and no add is in doubt, or no longer knows it. Only now does the job end here,
    /// which also releases its hold on the format.
    /// </summary>
    public void SettleWithdrawalCancelled(string evidence, DateTimeOffset atUtc)
    {
        RequirePendingWithdrawal();
        // Closed first, so ending the job is not mistaken for the job ending underneath an unresolved withdrawal.
        CloseWithdrawal(ProviderJobWithdrawalState.Cancelled, evidence, atUtc);
        Cancel("This copy was withdrawn because it is no longer needed.", atUtc, WithdrawnErrorCode);
    }

    /// <summary>
    /// The add was already sent, or the download already finished: a withdrawal cannot recall it. The job carries on under
    /// ordinary processing (reconciling an uncertain add, receiving a finished one) and keeps whatever hold it has.
    /// </summary>
    public void SettleWithdrawalNotRecalled(string evidence, DateTimeOffset atUtc)
    {
        RequirePendingWithdrawal();
        CloseWithdrawal(ProviderJobWithdrawalState.NotRecalled, evidence, atUtc);
        NextPollAtUtc = atUtc;
    }

    /// <summary>The provider registration was removed, so there is nobody left to ask; the job ends here.</summary>
    public void SettleWithdrawalAbandoned(string evidence, DateTimeOffset atUtc)
    {
        RequirePendingWithdrawal();
        CloseWithdrawal(ProviderJobWithdrawalState.Abandoned, evidence, atUtc);
        Cancel("This copy was withdrawn, but its source was removed before it could confirm.", atUtc, WithdrawnErrorCode);
    }

    /// <summary>
    /// Nothing the provider can say will settle the withdrawal, and the waiting period has passed: the job ends here and
    /// its hold goes, without knowing whether the add happened.
    /// </summary>
    public void SettleWithdrawalReleased(string evidence, DateTimeOffset atUtc)
    {
        RequirePendingWithdrawal();
        CloseWithdrawal(ProviderJobWithdrawalState.Released, evidence, atUtc);
        Cancel("This copy was withdrawn and released without its source confirming what happened.", atUtc, WithdrawnErrorCode);
    }

    public const string WithdrawnErrorCode = "WITHDRAWN";

    private void RequirePendingWithdrawal()
    {
        if (WithdrawalState != ProviderJobWithdrawalState.Pending)
        {
            throw new InvalidOperationException("No withdrawal is pending for this job.");
        }
    }

    private void CloseWithdrawal(ProviderJobWithdrawalState state, string evidence, DateTimeOffset atUtc)
    {
        WithdrawalState = state;
        WithdrawalSettledAtUtc = atUtc;
        WithdrawalLastAttemptAtUtc = atUtc;
        WithdrawalEvidence = BoundEvidence(evidence);
        UpdatedAtUtc = atUtc;
    }

    private static string BoundEvidence(string evidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(evidence);
        var trimmed = evidence.Trim();
        return trimmed.Length <= MaximumWithdrawalEvidenceLength
            ? trimmed
            : trimmed[..MaximumWithdrawalEvidenceLength];
    }

    /// <summary>
    /// Records that an administrator has asked the provider to prepare its
    /// verification session (a successful <c>interaction/start</c> call).
    /// Does not itself change <see cref="LifecycleState"/> — the job stays
    /// <see cref="ProviderAcquisitionJobLifecycleState.Waiting"/> until the
    /// next poll or provider push moves it.
    /// </summary>
    public void RecordInteractionSessionStarted(DateTimeOffset atUtc)
    {
        if (LifecycleState != ProviderAcquisitionJobLifecycleState.Waiting)
        {
            throw new InvalidOperationException(
                $"Cannot record an interaction session start while the job is {LifecycleState}.");
        }

        InteractionViewSessionStartedAtUtc = atUtc;
    }

    public void SetRetention(DateTimeOffset? expiresAtUtc, DateTimeOffset atUtc)
    {
        RetentionExpiresAtUtc = expiresAtUtc;
        UpdatedAtUtc = atUtc;
    }

    public void SetLocalAcquisition(Guid acquisitionJobId, DateTimeOffset atUtc)
    {
        if (acquisitionJobId == Guid.Empty)
            throw new ArgumentException("A local acquisition job ID is required.", nameof(acquisitionJobId));
        if (LocalAcquisitionJobId is { } existing && existing != acquisitionJobId)
            throw new InvalidOperationException("The provider job is already linked to a different local acquisition.");
        LocalAcquisitionJobId = acquisitionJobId;
        UpdatedAtUtc = atUtc;
    }

    public void SetExtensions(string? extensionsJson, DateTimeOffset atUtc)
    {
        ExtensionsJson = extensionsJson;
        UpdatedAtUtc = atUtc;
    }

    public ProviderAcquisitionJobOutput AddOutput(
        string outputId,
        ProviderOutputKind kind,
        string? role,
        string? filename,
        string? contentType,
        long? sizeBytes,
        string? uri,
        string? uriScheme,
        string? checksumsJson,
        DateTimeOffset? retentionExpiresAtUtc,
        DateTimeOffset atUtc,
        int? sequence = null)
    {
        var existing = _outputs.SingleOrDefault(output => string.Equals(output.OutputId, outputId, StringComparison.Ordinal));
        if (existing is not null)
        {
            existing.Update(kind, role, filename, contentType, sizeBytes, uri, uriScheme, checksumsJson,
                retentionExpiresAtUtc, sequence);
            UpdatedAtUtc = atUtc;
            return existing;
        }

        var output = new ProviderAcquisitionJobOutput(
            Id, outputId, kind, role, filename, contentType, sizeBytes, uri, uriScheme, checksumsJson,
            retentionExpiresAtUtc, atUtc, sequence);
        _outputs.Add(output);
        UpdatedAtUtc = atUtc;
        return output;
    }

    private void ApplyState(ProviderAcquisitionJobLifecycleState to, string? phase, DateTimeOffset atUtc)
    {
        if (!ProviderAcquisitionJobLifecycleTransitions.IsAllowed(LifecycleState, to))
        {
            throw new InvalidProviderAcquisitionJobTransitionException(LifecycleState, to);
        }

        var wasWaiting = LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting;
        var isWaiting = to == ProviderAcquisitionJobLifecycleState.Waiting;
        if (isWaiting && !wasWaiting)
        {
            WaitingSinceUtc = atUtc;
        }
        else if (!isWaiting && wasWaiting)
        {
            if (WaitingSinceUtc is { } since && atUtc > since)
            {
                AccumulatedWaiting += atUtc - since;
            }

            LeftWaitingAtUtc = atUtc;
            WaitingSinceUtc = null;
        }

        if (to == ProviderAcquisitionJobLifecycleState.Running)
        {
            FirstRanAtUtc ??= atUtc;
        }

        LifecycleState = to;
        Phase = phase;
        UpdatedAtUtc = atUtc;
        if (IsTerminal(to))
        {
            FormatHold = ProviderJobFormatHold.None;
            FormatHoldExpiresAtUtc = null;
            ApprovalHold = ProviderJobApprovalHold.None;
            if (WithdrawalState == ProviderJobWithdrawalState.Pending)
            {
                // A withdrawal is never left pending on a job that has ended: nothing would ever poll it again. The
                // reconciler closes a withdrawal itself before ending the job, so this is only reached when something
                // else ended the job, and it records that plainly rather than leaving the intent dangling.
                var finished = to == ProviderAcquisitionJobLifecycleState.Completed;
                CloseWithdrawal(
                    finished ? ProviderJobWithdrawalState.NotRecalled : ProviderJobWithdrawalState.Abandoned,
                    finished
                        ? "The job finished before the withdrawal was confirmed; it is received, not recalled."
                        : "The job ended here before the source confirmed the withdrawal.",
                    atUtc);
            }
        }
    }

    private static bool IsTerminal(ProviderAcquisitionJobLifecycleState state) => state is
        ProviderAcquisitionJobLifecycleState.Completed or
        ProviderAcquisitionJobLifecycleState.Failed or
        ProviderAcquisitionJobLifecycleState.Cancelled;
}

/// <summary>
/// The small, stable six-value lifecycle state from protocol v2 §8 — kept
/// deliberately separate from <see cref="AcquisitionJobStatus"/>, which
/// encodes Family Librarian's own post-fetch staging pipeline, a different
/// concern.
/// </summary>
public enum ProviderAcquisitionJobLifecycleState
{
    Queued,
    Running,
    Waiting,
    Completed,
    Failed,
    Cancelled
}

/// <summary>What a provider job's approval means for other downloads of the same requested format.</summary>
public enum ProviderJobFormatHold
{
    None,

    /// <summary>Approved and not yet handed to a downloader.</summary>
    Approved,

    /// <summary>The provider cannot yet say whether the download started.</summary>
    Unconfirmed
}

/// <summary>What a provider says is keeping an active approval from proceeding.</summary>
public enum ProviderJobApprovalHold
{
    None,

    /// <summary>The provider resumes by itself.</summary>
    Automatic,

    /// <summary>An administrator has to act, or the provider's explanation could not be read.</summary>
    ActionNeeded
}

/// <summary>
/// Where Family Librarian's withdrawal of one provider job stands. Only <see cref="Pending"/> is outstanding work; the
/// others record how it ended so an administrator, and a later reconciliation, can see what actually happened.
/// </summary>
public enum ProviderJobWithdrawalState
{
    /// <summary>Nobody has withdrawn this job.</summary>
    None,

    /// <summary>Withdrawal is recorded and not yet confirmed by the provider. Retried until it is.</summary>
    Pending,

    /// <summary>The provider ended the job with no add in doubt, or no longer knows it.</summary>
    Cancelled,

    /// <summary>The add had been sent or the download finished first; it was not, and cannot be, recalled.</summary>
    NotRecalled,

    /// <summary>The provider registration is gone, so the withdrawal could not be confirmed with anyone.</summary>
    Abandoned,

    /// <summary>No answer could settle it, so the hold was given up after the waiting period. The add may have happened.</summary>
    Released
}

/// <summary>Why nothing needs a provider job any more.</summary>
public enum ProviderJobWithdrawalReason
{
    /// <summary>No active participant still wants this requested format.</summary>
    NoRemainingDemand,

    /// <summary>The request was closed (cancelled or marked not available).</summary>
    RequestClosed,

    /// <summary>Another copy already fulfilled the format.</summary>
    FormatFulfilled,

    /// <summary>An administrator cancelled a copy whose add could not be ruled out.</summary>
    AdministratorCancelled
}

/// <summary>Protocol v2 §8a's three output kinds.</summary>
public enum ProviderOutputKind
{
    Unknown,
    File,
    Uri,
    Descriptor
}

public static class ProviderAcquisitionJobLifecycleTransitions
{
    public const ProviderAcquisitionJobLifecycleState InitialState = ProviderAcquisitionJobLifecycleState.Queued;

    private static readonly Dictionary<ProviderAcquisitionJobLifecycleState, ProviderAcquisitionJobLifecycleState[]> Allowed = new()
    {
        [ProviderAcquisitionJobLifecycleState.Queued] =
        [
            ProviderAcquisitionJobLifecycleState.Queued,
            ProviderAcquisitionJobLifecycleState.Running,
            ProviderAcquisitionJobLifecycleState.Waiting,
            ProviderAcquisitionJobLifecycleState.Completed,
            ProviderAcquisitionJobLifecycleState.Failed,
            ProviderAcquisitionJobLifecycleState.Cancelled
        ],
        [ProviderAcquisitionJobLifecycleState.Running] =
        [
            // A provider may put a job back in its queue, for example while it waits for something it depends on.
            ProviderAcquisitionJobLifecycleState.Queued,
            ProviderAcquisitionJobLifecycleState.Running,
            ProviderAcquisitionJobLifecycleState.Waiting,
            ProviderAcquisitionJobLifecycleState.Completed,
            ProviderAcquisitionJobLifecycleState.Failed,
            ProviderAcquisitionJobLifecycleState.Cancelled
        ],
        [ProviderAcquisitionJobLifecycleState.Waiting] =
        [
            // After an approval or another human step, the job may be queued again before it runs.
            ProviderAcquisitionJobLifecycleState.Queued,
            ProviderAcquisitionJobLifecycleState.Running,
            ProviderAcquisitionJobLifecycleState.Waiting,
            ProviderAcquisitionJobLifecycleState.Completed,
            ProviderAcquisitionJobLifecycleState.Failed,
            ProviderAcquisitionJobLifecycleState.Cancelled
        ],
        // Completed, Failed, and Cancelled are terminal -- except that each
        // allows a self-transition. A provider may legitimately report the
        // same terminal state again (a fast provider whose very first status
        // check already reads "completed", or a poll that lands after
        // another has already recorded the same outcome); re-recording the
        // same terminal state must be a safe idempotent no-op, not a thrown
        // transition error, matching protocol v2's idempotency posture
        // throughout the rest of the acquire flow.
        [ProviderAcquisitionJobLifecycleState.Completed] = [ProviderAcquisitionJobLifecycleState.Completed],
        [ProviderAcquisitionJobLifecycleState.Failed] = [ProviderAcquisitionJobLifecycleState.Failed],
        [ProviderAcquisitionJobLifecycleState.Cancelled] = [ProviderAcquisitionJobLifecycleState.Cancelled]
    };

    public static bool IsAllowed(ProviderAcquisitionJobLifecycleState from, ProviderAcquisitionJobLifecycleState to) =>
        Allowed.TryGetValue(from, out var targets) && Array.IndexOf(targets, to) >= 0;
}

public sealed class InvalidProviderAcquisitionJobTransitionException(
    ProviderAcquisitionJobLifecycleState from, ProviderAcquisitionJobLifecycleState to)
    : InvalidOperationException($"A provider acquisition job cannot move from {from} to {to}.")
{
    public ProviderAcquisitionJobLifecycleState From { get; } = from;

    public ProviderAcquisitionJobLifecycleState To { get; } = to;
}
