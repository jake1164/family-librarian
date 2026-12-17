using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Requests;

/// <summary>Who, if anyone, has to act on one requested format right now.</summary>
public enum RequestAttention
{
    None,

    /// <summary>An administrator decision or intervention is outstanding. Only this counts toward Needs attention.</summary>
    Administrator,

    /// <summary>The requester has an open question. Never administrator work by itself.</summary>
    Requester
}

/// <summary>Why a format needs an administrator. These are the Needs attention reason filters.</summary>
public enum RequestAttentionReason
{
    None,

    /// <summary>A candidate or provider offer is waiting for an acquisition approval.</summary>
    Approval,

    /// <summary>A person has to choose, identify or resolve a copy; nothing is left for the system to try.</summary>
    MatchReview,

    /// <summary>A copy was received but could not be published; recovery reuses that copy.</summary>
    PublishingFailure,

    /// <summary>A specific condition at a source needs an administrator and has a supported action.</summary>
    ReadinessAction
}

/// <summary>
/// Administrator-only lifecycle of one requested format. Derived on demand from facts Family Librarian already stores;
/// it is never persisted and there is no state machine behind it.
/// </summary>
/// <param name="Code">A stable lifecycle code. Existing <see cref="RequestFormatProgress"/> codes keep their spelling.</param>
/// <param name="AdminText">Plain administrator wording. May name sources; never shown to a requester.</param>
/// <param name="ActionableCandidateCount">Copies a person could approve now, across sources, counting each once.</param>
/// <param name="BlockedCandidateCount">Copies found that a source's policy does not allow; not approvable.</param>
public sealed record FormatAttentionView(
    string Code,
    RequestAttention Attention,
    RequestAttentionReason Reason,
    string AdminText,
    int ActionableCandidateCount = 0,
    int BlockedCandidateCount = 0,
    IReadOnlyList<string>? SourceNames = null,
    IReadOnlyList<string>? BlockedReasons = null,
    bool CanRetryWithdrawal = false)
{
    /// <summary>
    /// The short words for a chip: what an administrator has to do, or the one quiet lifecycle state. Null where the
    /// progress the file or provider job already produced reads better.
    /// </summary>
    public string? Label => Code == RequestFormatLifecycle.ApprovalPaused && Attention == RequestAttention.Administrator
        ? "Paused, needs you"
        : Attention == RequestAttention.Administrator
        ? Reason switch
        {
            RequestAttentionReason.Approval => "Needs approval",
            RequestAttentionReason.MatchReview => "Needs review",
            RequestAttentionReason.PublishingFailure => "Publishing failed",
            RequestAttentionReason.ReadinessAction => "Source action needed",
            _ => null
        }
        : Code switch
        {
            RequestFormatLifecycle.PolicyBlocked => "Blocked by source policy",
            RequestFormatLifecycle.ApprovedWaiting => "Approved, waiting",
            RequestFormatLifecycle.ApprovedHeld => "Approved, held",
            RequestFormatLifecycle.PendingReconciliation => "Confirming with source",
            RequestFormatLifecycle.NotCollected => "Finished, not collected",
            RequestFormatLifecycle.WithdrawalPending => "Withdrawal pending",
            RequestFormatLifecycle.AwaitingNextCheck => "Awaiting next check",
            _ => null
        };
}

/// <summary>
/// What is known about one format. Every field is a fact already stored locally; anything a provider has not reported is
/// left at its neutral value, which reads as unknown rather than as a condition.
/// </summary>
/// <param name="HasArtifact">A received copy exists that is not ruled out, unmatched, rejected or destroyed.</param>
/// <param name="JobState">The newest provider job that has not completed or been cancelled.</param>
/// <param name="JobInteractionType">The open string the provider reported with a waiting job, e.g. <c>approval</c>.</param>
/// <param name="JobInteractionMessage">The provider's own words; untrusted text for an administrator.</param>
/// <param name="ActionableReviewCandidates">Stored review copies whose source can still fetch them and that were not declined.</param>
/// <param name="ActionableSupervisedCandidates">Copies a supervised search offered that an administrator may still request.</param>
/// <param name="BlockedSupervisedCandidates">Copies a supervised search found that the source's policy blocks.</param>
/// <param name="WithdrawalPending">Family Librarian no longer needs a copy it asked a source for, and the source has not confirmed the cancellation.</param>
/// <param name="WithdrawalUnconfirmed">A withdrawn copy whose add the source cannot yet rule out. It still holds the format.</param>
/// <param name="WithdrawalAttempts">How many times the source has been asked to stop it.</param>
/// <param name="WithdrawalEvidence">What the last attempt found, in Family Librarian's own words; never provider prose.</param>
public sealed record FormatLifecycleFacts(
    Guid FormatId,
    RequestStatus RequestStatus,
    RequestFormatStatus FormatStatus,
    bool QuestionOpen = false,
    bool HasArtifact = false,
    ProviderAcquisitionJobLifecycleState? JobState = null,
    string? JobPhase = null,
    string? JobInteractionType = null,
    string? JobInteractionMessage = null,
    ProviderJobFormatHold JobHold = ProviderJobFormatHold.None,
    int ActionableReviewCandidates = 0,
    IReadOnlyCollection<string>? ReviewSources = null,
    int ActionableSupervisedCandidates = 0,
    int BlockedSupervisedCandidates = 0,
    IReadOnlyCollection<string>? SupervisedSources = null,
    IReadOnlyCollection<string>? BlockedReasons = null,
    bool WithdrawalPending = false,
    bool WithdrawalUnconfirmed = false,
    int WithdrawalAttempts = 0,
    string? WithdrawalEvidence = null,
    ProviderJobApprovalHold JobApprovalHold = ProviderJobApprovalHold.None);

/// <summary>
/// The server-side format lifecycle. It extends <see cref="RequestFormatProgress"/> rather than replacing it: the base
/// progress still describes the file or provider job, and this adds the administrator's side of the same format.
/// Tasks counts, the Needs attention queue and the request pages all read this one result.
/// </summary>
public static class RequestFormatLifecycle
{
    public const string AwaitingApproval = "AwaitingApproval";

    /// <summary>The source stopped waiting for the download to be allowed; an administrator resumes or cancels it.</summary>
    public const string ApprovalPaused = "ApprovalPaused";
    public const string PolicyBlocked = "PolicyBlocked";
    public const string ApprovedWaiting = "ApprovedWaiting";
    public const string ApprovedHeld = "ApprovedHeld";
    public const string ApprovedHeldAction = "ApprovedHeldAction";
    public const string PendingReconciliation = "PendingReconciliation";
    public const string NotCollected = "NotCollected";
    public const string WithdrawalPending = "WithdrawalPending";
    public const string AwaitingNextCheck = "AwaitingNextCheck";

    /// <summary>Requester-safe stand-ins: a requester never sees an approval, hold or policy fact.</summary>
    public const string LibrarianReviewing = "LibrarianReviewing";
    public const string BeingArranged = "BeingArranged";

    /// <summary>
    /// Projects one format. <paramref name="baseProgress"/> is what <see cref="RequestFormatProgress"/> already said for the
    /// file or provider job, or null when there is nothing yet.
    /// </summary>
    public static FormatAttentionView Project(RequestFormatProgressView? baseProgress, FormatLifecycleFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var code = baseProgress?.Code;
        var text = baseProgress?.Description ?? string.Empty;
        FormatAttentionView Quiet(string? overrideCode = null, string? overrideText = null) =>
            new(overrideCode ?? code ?? facts.FormatStatus.ToString(), RequestAttention.None, RequestAttentionReason.None,
                overrideText ?? text);

        // A copy nobody needs any more that its source has not yet confirmed is still outstanding work, however finished the
        // format or request is. It is the one fact that outlives a closed request, so an administrator can see it, and it
        // takes precedence over every ordinary case: an add that cannot be ruled out is reconciled, never hidden.
        if (facts.WithdrawalPending)
        {
            var requestOpen = facts.RequestStatus is RequestStatus.PendingAcquisition or RequestStatus.NeedsReview;
            var lastCheck = string.IsNullOrWhiteSpace(facts.WithdrawalEvidence)
                ? string.Empty
                : $" Last check: {facts.WithdrawalEvidence}";
            const string reconcile = " To reconcile, check the source under Settings > Sources, then retry. If the " +
                "source is gone for good, switch it off there to release this after 48 hours.";
            if (facts.WithdrawalUnconfirmed)
            {
                return new FormatAttentionView(
                    requestOpen ? PendingReconciliation : WithdrawalPending, RequestAttention.None, RequestAttentionReason.None,
                    "Withdrawal pending: the source has not confirmed whether the download started. This format is held, " +
                    "so nothing else starts for it automatically, and cancelling cannot recall a request already sent. " +
                    "It is retried automatically." + lastCheck + reconcile,
                    CanRetryWithdrawal: true);
            }

            return new FormatAttentionView(
                WithdrawalPending, RequestAttention.None, RequestAttentionReason.None,
                "A copy is being withdrawn. The source has not confirmed the cancellation yet; " +
                (facts.WithdrawalAttempts > 0
                    ? $"it has been asked {Plural(facts.WithdrawalAttempts, "time", "times")} and is retried automatically."
                    : "it is retried automatically.") + lastCheck + reconcile,
                CanRetryWithdrawal: true);
        }

        // A format that is finished, or whose request is no longer open, has nothing outstanding. This is also what
        // clears candidate attention once another source has fulfilled the format.
        if (facts.FormatStatus != RequestFormatStatus.Requested ||
            facts.RequestStatus is not (RequestStatus.PendingAcquisition or RequestStatus.NeedsReview))
        {
            return Quiet();
        }

        // What is already past downloading. Security-scan states have their own queue and are not counted here.
        switch (code)
        {
            case "PublishingNeedsAttention":
                return Needs(code, RequestAttentionReason.PublishingFailure,
                    "Publishing failed. Retry publishing the file already received; nothing new is downloaded.");
            case "IdentityReviewRequired":
                return Needs(code, RequestAttentionReason.MatchReview,
                    "A received file could not be matched to this book. Identify it or choose another copy.");
        }

        if (facts.HasArtifact)
        {
            return Quiet();
        }

        var job = facts.JobState;
        var jobIsLive = job is ProviderAcquisitionJobLifecycleState.Queued or ProviderAcquisitionJobLifecycleState.Running
            or ProviderAcquisitionJobLifecycleState.Waiting;

        if (jobIsLive)
        {
            // The source has finished, so what it could not say earlier about the start no longer matters.
            if (ProviderJobPickup.HasFailed(facts.JobPhase))
            {
                return Quiet(NotCollected,
                    "The source finished this download, but the file could not be collected. It is tried again.");
            }

            // An outcome the provider cannot yet state comes before any other grant case, and nothing else is started.
            if (facts.JobHold == ProviderJobFormatHold.Unconfirmed)
            {
                return Quiet(PendingReconciliation,
                    "Waiting for the source to confirm whether the download started. Nothing else is started for this " +
                    "format, and cancelling cannot recall a request already sent.");
            }

            if (job == ProviderAcquisitionJobLifecycleState.Waiting)
            {
                if (string.Equals(facts.JobInteractionType, "approval", StringComparison.Ordinal))
                {
                    if (ProviderJobPause.IsPaused(facts.JobPhase))
                    {
                        return Needs(ApprovalPaused, RequestAttentionReason.Approval,
                            "The source did not allow the download in time, so waiting has paused. Resume or cancel it in " +
                            "the Approval section of the request.");
                    }

                    return Needs(AwaitingApproval, RequestAttentionReason.Approval,
                        "A copy is waiting for your approval. Its choices are in the Approval section of the request.");
                }

                if (string.Equals(facts.JobInteractionType, "external-action", StringComparison.Ordinal))
                {
                    var reason = string.IsNullOrWhiteSpace(facts.JobInteractionMessage)
                        ? string.Empty
                        : $" The source says: {Truncate(facts.JobInteractionMessage)}";
                    if (facts.JobApprovalHold == ProviderJobApprovalHold.ActionNeeded)
                    {
                        return Needs(ApprovedHeldAction, RequestAttentionReason.ReadinessAction,
                            "Approved, but the source cannot continue until you act. Open the request's Approval section." +
                            reason);
                    }

                    if (facts.JobApprovalHold == ProviderJobApprovalHold.Automatic)
                    {
                        return Quiet(ApprovedHeld,
                            "Approval recorded. The source is holding it and resumes by itself." + reason);
                    }

                    return Quiet(ApprovedWaiting,
                        "Approval recorded. The download starts when the source allows it; no further approval is needed." + reason);
                }

                if (!string.IsNullOrEmpty(facts.JobInteractionType))
                {
                    return Needs("AwaitingProviderAction", RequestAttentionReason.ReadinessAction,
                        "The source needs a step from you before it can continue. Open provider interactions.");
                }

                return Quiet();
            }

            if (ProviderJobPause.IsPaused(facts.JobPhase))
            {
                return Needs(code ?? "AcquisitionPaused", RequestAttentionReason.ReadinessAction, text);
            }

            return Quiet();
        }

        if (facts.QuestionOpen)
        {
            return new FormatAttentionView(
                RequestFormatProgress.QuestionOpen.Code, RequestAttention.Requester, RequestAttentionReason.None,
                "A question about this copy is waiting for the requester.");
        }

        // No download is in flight, so what is on offer is what matters. This outranks "no source has this yet".
        var actionable = facts.ActionableReviewCandidates + facts.ActionableSupervisedCandidates;
        if (actionable > 0)
        {
            var sources = Distinct(facts.ReviewSources, facts.SupervisedSources);
            var text1 = $"{Plural(actionable, "copy", "copies")} found" +
                (sources.Length > 0 ? $" by {string.Join(", ", sources)}" : string.Empty) +
                " waiting for your approval" +
                (facts.BlockedSupervisedCandidates > 0
                    ? $"; {facts.BlockedSupervisedCandidates} more blocked by source policy."
                    : ".");
            return new FormatAttentionView(
                AwaitingApproval, RequestAttention.Administrator, RequestAttentionReason.Approval, text1,
                actionable, facts.BlockedSupervisedCandidates, sources, facts.BlockedReasons?.ToArray());
        }

        if (facts.BlockedSupervisedCandidates > 0)
        {
            return new FormatAttentionView(
                PolicyBlocked, RequestAttention.None, RequestAttentionReason.None,
                $"{Plural(facts.BlockedSupervisedCandidates, "copy", "copies")} found, all blocked by source policy. " +
                "There is nothing to approve; the request is still being looked after.",
                0, facts.BlockedSupervisedCandidates, null, facts.BlockedReasons?.ToArray());
        }

        switch (code)
        {
            case "AcquisitionFailed":
                return Needs(code, RequestAttentionReason.ReadinessAction, text);
            case "NoAcceptableCopy":
                return Needs(code, RequestAttentionReason.MatchReview, text);
            // A file that is gone says nothing about what happens next, for example after a wrong copy was replaced.
            case RequestFormatProgress.FileRemovedCode:
            case null:
                return Quiet(AwaitingNextCheck, "Waiting for the next scheduled check.");
            default:
                return Quiet();
        }

        FormatAttentionView Needs(string c, RequestAttentionReason reason, string adminText) =>
            new(c, RequestAttention.Administrator, reason, adminText);
    }

    /// <summary>
    /// Projects every format of one request. A request an administrator has put into review, with no format showing why,
    /// is a review of the request itself: each format still waiting on nothing else is then the thing to review.
    /// </summary>
    public static IReadOnlyDictionary<Guid, FormatAttentionView> ProjectRequest(
        IReadOnlyList<(RequestFormatProgressView? Base, FormatLifecycleFacts Facts)> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        var result = formats.ToDictionary(item => item.Facts.FormatId, item => Project(item.Base, item.Facts));
        if (formats.Count > 0 && formats[0].Facts.RequestStatus == RequestStatus.NeedsReview &&
            result.Values.All(view => view.Attention == RequestAttention.None))
        {
            foreach (var (baseProgress, facts) in formats)
            {
                if (facts.FormatStatus == RequestFormatStatus.Requested && result[facts.FormatId] is
                    { Code: AwaitingNextCheck })
                {
                    result[facts.FormatId] = new FormatAttentionView(
                        baseProgress?.Code ?? "NeedsReview", RequestAttention.Administrator, RequestAttentionReason.MatchReview,
                        "This request is marked for review. Open it to choose a source or resolve it.");
                }
            }
        }

        return result;
    }

    /// <summary>
    /// What a requester may be told. Approval, hold, reconciliation and policy facts collapse to generic wording; every
    /// other stage keeps the base progress the requester already saw.
    /// </summary>
    public static RequestFormatProgressView? ForRequester(RequestFormatProgressView? baseProgress, FormatAttentionView attention)
    {
        ArgumentNullException.ThrowIfNull(attention);
        return attention.Code switch
        {
            AwaitingNextCheck when baseProgress?.Code == RequestFormatProgress.FileRemovedCode =>
                Requester(AwaitingNextCheck, "Waiting for the next scheduled check."),
            AwaitingApproval or ApprovalPaused => Requester(LibrarianReviewing, "A librarian is reviewing this."),
            ApprovedWaiting or ApprovedHeld or ApprovedHeldAction or PendingReconciliation or NotCollected => Requester(BeingArranged, "This is being arranged."),
            _ => baseProgress
        };

        static RequestFormatProgressView Requester(string code, string description) => new(code, description);
    }

    private static string Plural(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";

    private static string[] Distinct(params IReadOnlyCollection<string>?[] lists) =>
        lists.Where(list => list is not null).SelectMany(list => list!)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];
}

/// <summary>
/// How many formats need an administrator, and why. A format is counted once however many candidates it has, and once
/// however many people share the request. Routine waiting, a recorded approval and a requester question are not counted.
/// </summary>
public sealed record FormatAttentionCounts(int Total, int Approval, int MatchReview, int PublishingFailure, int ReadinessAction)
{
    public static FormatAttentionCounts From(IEnumerable<BookRequestView> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var needing = requests
            .SelectMany(request => request.Formats)
            .Where(format => format.Attention is { Attention: RequestAttention.Administrator })
            .Select(format => format.Attention!.Reason)
            .ToArray();
        return new(
            needing.Length,
            needing.Count(reason => reason == RequestAttentionReason.Approval),
            needing.Count(reason => reason == RequestAttentionReason.MatchReview),
            needing.Count(reason => reason == RequestAttentionReason.PublishingFailure),
            needing.Count(reason => reason == RequestAttentionReason.ReadinessAction));
    }

    /// <summary>Whether this format belongs under a reason filter; null or empty means any administrator reason.</summary>
    public static bool Matches(RequestFormatView format, RequestAttentionReason? reason)
    {
        ArgumentNullException.ThrowIfNull(format);
        return format.Attention is { Attention: RequestAttention.Administrator } attention &&
            (reason is null || attention.Reason == reason);
    }
}
