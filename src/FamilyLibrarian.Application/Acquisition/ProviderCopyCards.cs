using System.Text.Json;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// The release an administrator was shown when they asked for a copy that needs approval. Every text is the source's own.
/// A fact the source did not give stays null, and no link is kept.
/// </summary>
public sealed record ProviderCopyRelease(
    string? Title,
    string? Author,
    string? ReleaseName,
    string? Format,
    string? Language,
    long? SizeBytes,
    string? SourceSummary,
    string? ReleaseConcern,
    string? Availability,
    string? PolicyReason,
    string? CostState,
    string? CostSummary,
    long? CostBytes,
    DateTimeOffset ObservedAtUtc,
    DateTimeOffset? CostObservedAtUtc = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ProviderCopyRelease From(FulfillmentOption option, DateTimeOffset observedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(option);
        return new(
            option.Title, option.Author, option.ReleaseName, option.Format, option.Language, option.SizeBytes,
            option.AdminSourceSummary, option.ReleaseConcern, option.AcquisitionTerms?.Availability.ToString(),
            option.AcquisitionTerms?.Reason, option.AcquisitionTerms?.Cost?.State.ToString(),
            option.AcquisitionTerms?.Cost?.Summary, option.AcquisitionTerms?.Cost?.Bytes, observedAtUtc,
            option.AcquisitionTerms?.Cost?.ObservedAtUtc);
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Null when nothing was recorded or it cannot be read: unknown, never a guess.</summary>
    public static ProviderCopyRelease? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ProviderCopyRelease>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What a copy being chosen means for the other copies of the same requested format.</summary>
public enum ProviderCopyAlternatives
{
    /// <summary>Nothing is chosen yet, or the chosen copy ended: another copy may be asked for.</summary>
    Open,

    /// <summary>Approved and still waiting at the source: another copy starts only after the administrator accepts that.</summary>
    AcknowledgeToStart,

    /// <summary>The copy is moving, uncertain, being withdrawn or delivered: no other copy is started.</summary>
    Closed
}

/// <summary>Where one chosen copy stands, for the administrator.</summary>
/// <param name="Stage">A stable code for the card's stage.</param>
/// <param name="ChipStatus">The format status the shared status chip colors by.</param>
/// <param name="ProgressCode">The shared progress code the status chip colors by.</param>
public sealed record ProviderCopyStage(
    string Stage,
    string Label,
    string Explanation,
    ProviderCopyAlternatives Alternatives,
    string ChipStatus = nameof(RequestFormatStatus.Requested),
    string? ProgressCode = null,
    bool CanCancel = false,
    bool CanRetryWithdrawal = false,
    Uri? DeliveryUri = null,
    bool CanReconcile = false);

/// <summary>
/// One chosen copy, from asking for it to delivery. Derived on demand from the job, the format's own progress and, while
/// the job waits, what its source says now; nothing here is stored and nothing is started by reading it.
/// </summary>
public static class ProviderCopyCards
{
    /// <summary>
    /// Which jobs have a recorded release, are still in the approval flow or
    /// holding its format, or one its source has recorded approval events for.
    /// </summary>
    public static bool IsApprovalCopy(ProviderAcquisitionJob job, bool hasApprovalEvents)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.ReviewedReleaseJson is not null || job.IsApprovalFlow ||
            job.FormatHold != ProviderJobFormatHold.None || hasApprovalEvents;
    }

    /// <summary>Per format: every copy still open, or else the newest one, so its outcome stays on screen.</summary>
    public static IReadOnlyList<ProviderAcquisitionJob> Select(IEnumerable<ProviderAcquisitionJob> approvalCopies) =>
        approvalCopies
            .GroupBy(job => job.RequestFormatId)
            .SelectMany(group =>
            {
                var open = group.Where(job => !IsTerminal(job.LifecycleState)).OrderBy(job => job.CreatedAtUtc).ToArray();
                return open.Length > 0 ? open : [group.OrderByDescending(job => job.CreatedAtUtc).First()];
            })
            .ToArray();

    /// <param name="format">The administrator's own view of the format.</param>
    /// <param name="isCurrentFile">Whether the format's newest received file came from this job.</param>
    /// <param name="live">What the source says about a waiting job now, when it was asked.</param>
    /// <param name="isFileDiscarded">Whether that file was destroyed, rejected or ruled out.</param>
    public static ProviderCopyStage Describe(
        ProviderAcquisitionJob job, RequestFormatView format, bool isCurrentFile, ProviderApprovalView? live,
        bool isFileDiscarded = false)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(format);

        if (job.IsWithdrawalPending)
        {
            return new(
                "Withdrawing", "Withdrawal pending",
                "The source has not confirmed the withdrawal yet, so no other copy of this format is started. It is " +
                "retried automatically. A download already sent cannot be recalled." +
                (string.IsNullOrWhiteSpace(job.WithdrawalEvidence) ? "" : $" Last check: {job.WithdrawalEvidence}"),
                ProviderCopyAlternatives.Closed, ProgressCode: RequestFormatLifecycle.WithdrawalPending,
                CanRetryWithdrawal: true);
        }

        if (job.LocalAcquisitionJobId is not null && job.LifecycleState != ProviderAcquisitionJobLifecycleState.Failed)
        {
            var received = DescribeReceived(format, isCurrentFile, isFileDiscarded);
            return job.NextPollAtUtc is null ? received : received with
            {
                Explanation = received.Explanation + " Family Librarian still needs to finish processing the saved result.",
                Alternatives = ProviderCopyAlternatives.Closed,
                CanReconcile = true
            };
        }

        return job.LifecycleState switch
        {
            ProviderAcquisitionJobLifecycleState.Cancelled => DescribeCancelled(job),
            ProviderAcquisitionJobLifecycleState.Failed => DescribeFailed(job),
            ProviderAcquisitionJobLifecycleState.Completed => DescribeReceived(format, isCurrentFile, isFileDiscarded),
            _ => DescribeOpen(job, live)
        };
    }

    private static ProviderCopyStage DescribeOpen(ProviderAcquisitionJob job, ProviderApprovalView? live)
    {
        if (ProviderJobPickup.HasFailed(job.Phase))
        {
            return new(
                "NotCollected", "Finished, not collected",
                "The source finished this download, but Family Librarian could not collect the file. " +
                $"{job.ProgressMessage} It keeps trying.",
                ProviderCopyAlternatives.Closed, ProgressCode: RequestFormatLifecycle.NotCollected);
        }

        var waiting = job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting;
        // The source's current word outranks the last poll's, which can be up to a minute old.
        var authorization = live?.Authorization?.State;
        if (job.FormatHold == ProviderJobFormatHold.Unconfirmed || authorization == ProviderAuthorizationState.Uncertain)
        {
            return new(
                "Confirming", "Confirming with source",
                "The source cannot yet say whether the download started. Nothing else is started for this format until " +
                "it does, and cancelling cannot recall a request already sent.",
                ProviderCopyAlternatives.Closed, ProgressCode: RequestFormatLifecycle.PendingReconciliation,
                CanCancel: waiting);
        }

        if (job.ProviderJobId is null)
        {
            return new(
                "Preparing", "Preparing",
                "The source was asked to prepare this copy and has not answered yet. The same request is sent again, so " +
                "no second job is created. Nothing is approved.",
                ProviderCopyAlternatives.Closed, ProgressCode: "AcquisitionInProgress");
        }

        if (waiting)
        {
            var offered = live?.Offer is { Actions.Count: > 0 };
            if (authorization == ProviderAuthorizationState.Active ||
                !offered && (job.InteractionType == "external-action" || job.FormatHold == ProviderJobFormatHold.Approved))
            {
                // What the source says now outranks the last poll's record; an unreachable source leaves that record.
                var hold = live?.Authorization is { } current ? ProviderApprovalTerms.HoldKind(current) : job.ApprovalHold;
                if (hold == ProviderJobApprovalHold.ActionNeeded)
                {
                    return new(
                        "ApprovedHeldAction", "Approved, needs you",
                        "Approval recorded, but the source cannot continue until you act. Your approval keeps its terms.",
                        ProviderCopyAlternatives.AcknowledgeToStart,
                        ProgressCode: RequestFormatLifecycle.ApprovedHeldAction, CanCancel: true);
                }

                if (hold == ProviderJobApprovalHold.Automatic)
                {
                    return new(
                        "ApprovedHeld", "Approved, held",
                        "Approval recorded. The source is holding it and resumes by itself; nothing needs doing.",
                        ProviderCopyAlternatives.AcknowledgeToStart, ProgressCode: RequestFormatLifecycle.ApprovedHeld,
                        CanCancel: true);
                }

                return new(
                    "ApprovedWaiting", "Approved, waiting",
                    "Approval recorded. The download starts when the source allows it; no further approval is needed.",
                    ProviderCopyAlternatives.AcknowledgeToStart, ProgressCode: RequestFormatLifecycle.ApprovedWaiting,
                    CanCancel: true);
            }

            if (ProviderJobPause.IsPaused(live is null ? job.Phase : live.Phase ?? job.Phase))
            {
                // Answered, and offering no choices: the source's own message, shown with the card, says why.
                var cannotResume = live is { Unreachable: false } && !offered;
                return new(
                    "ApprovalPaused", "Paused",
                    "The source did not allow the download in time, so it has stopped checking. Nothing downloaded and " +
                    "nothing was ruled out. " +
                    (cannotResume
                        ? "The source does not offer to resume it right now. You can still cancel this copy."
                        : "Resume waiting, or cancel this copy."),
                    ProviderCopyAlternatives.Open, ProgressCode: RequestFormatLifecycle.ApprovalPaused, CanCancel: true);
            }

            if (offered || job.InteractionType == "approval")
            {
                return new(
                    "AwaitingApproval", "Needs approval", "Nothing downloads until you approve it.",
                    ProviderCopyAlternatives.Open, ProgressCode: RequestFormatLifecycle.AwaitingApproval, CanCancel: true);
            }

            if (job.InteractionType is null)
            {
                return new(
                    "Preparing", "Preparing",
                    "The source has the request and has not described its choices yet. Nothing is approved.",
                    ProviderCopyAlternatives.Open, ProgressCode: "AcquisitionInProgress");
            }

            return new(
                "SourceActionNeeded", "Source action needed",
                "The source needs a step from you before it can continue. Open provider interactions.",
                ProviderCopyAlternatives.Closed, ProgressCode: "AwaitingProviderAction", CanCancel: true);
        }

        if (ProviderJobPause.IsPaused(job.Phase))
        {
            return new(
                "Paused", "Paused", "The download is paused at the source.",
                ProviderCopyAlternatives.Closed, ProgressCode: "AcquisitionPaused", CanCancel: job.CanCancelAutomaticDownload);
        }

        // "Downloading" is claimed only when the source says so.
        return string.Equals(job.Phase, "downloading", StringComparison.OrdinalIgnoreCase)
            ? new(
                "Downloading", "Downloading", "The source is downloading this copy.",
                ProviderCopyAlternatives.Closed, ProgressCode: "AcquisitionInProgress", CanCancel: job.CanCancelAutomaticDownload)
            : new(
                "WithSource", "Waiting for provider status", "Family Librarian is waiting for an update on this acquisition.",
                ProviderCopyAlternatives.Closed, ProgressCode: "AcquisitionInProgress", CanCancel: job.CanCancelAutomaticDownload);
    }

    private static ProviderCopyStage DescribeCancelled(ProviderAcquisitionJob job)
    {
        if (job.ErrorCode == CandidatePolicy.ErrorCode)
        {
            return Ended("Blocked", "Blocked by source policy", job.ErrorMessage ?? "The source's policy does not allow this copy.");
        }

        return job.WithdrawalState switch
        {
            ProviderJobWithdrawalState.Cancelled => Ended(
                "Withdrawn", "Withdrawn", "The source confirmed the withdrawal. This copy was not downloaded."),
            ProviderJobWithdrawalState.Abandoned => Ended(
                "Withdrawn", "Withdrawn", "The source was removed before it could confirm the withdrawal."),
            ProviderJobWithdrawalState.Released => Ended(
                "Withdrawn", "Released",
                "The source never confirmed the withdrawal, so this format was released. The copy may still have downloaded there."),
            _ => Ended("Ended", "Ended", job.ErrorMessage ?? "This copy ended before anything was received.")
        };
    }

    private static ProviderCopyStage DescribeFailed(ProviderAcquisitionJob job)
    {
        var reason = string.IsNullOrWhiteSpace(job.ErrorMessage) ? "The source gave no reason." : job.ErrorMessage;
        // An approval that ran out or was refused before anything ran says nothing against the copy.
        return job.IsApprovalFlow && job.FirstRanAtUtc is null
            ? Ended("Ended", "Approval ended", $"Ended before anything downloaded. {reason} You can review the copy again.")
            : new(
                "Failed", "Failed", reason, ProviderCopyAlternatives.Open, ProgressCode: "AcquisitionFailed");
    }

    private static ProviderCopyStage DescribeReceived(RequestFormatView format, bool isCurrentFile, bool isFileDiscarded)
    {
        var delivered = format.Status == RequestFormatStatus.Available;
        if (!isCurrentFile)
        {
            return new(
                "Received", "Received",
                "This copy was received. It is not the file this format's progress now describes.",
                delivered ? ProviderCopyAlternatives.Closed : ProviderCopyAlternatives.Open,
                delivered ? nameof(RequestFormatStatus.Available) : nameof(RequestFormatStatus.Requested));
        }

        var code = format.Progress?.Code;
        if (delivered || code == "Available")
        {
            return new(
                "Delivered", "Delivered", "Available in the family library.", ProviderCopyAlternatives.Closed,
                nameof(RequestFormatStatus.Available), "Available", DeliveryUri: format.ExternalActionUri);
        }

        ProviderCopyStage Closed(string stage, string label, string explanation) =>
            new(stage, label, explanation, ProviderCopyAlternatives.Closed, ProgressCode: code);
        ProviderCopyStage NotUsed(string label, string explanation) =>
            new("NotUsed", label, explanation, ProviderCopyAlternatives.Open, ProgressCode: code);

        // The format's progress can already be about something else, such as other copies waiting for approval, so a
        // discarded file is never described by it.
        if (isFileDiscarded)
        {
            return new(
                "NotUsed", "Not used", "The received file is no longer in use. Another copy can be chosen.",
                ProviderCopyAlternatives.Open, ProgressCode: RequestFormatProgress.FileRemovedCode);
        }

        return code switch
        {
            "SecurityReviewRequired" or "AwaitingApproval" => Closed(
                "NeedsDecision", "Needs your decision", "The received file waits for your decision under Security scans."),
            "IdentityReviewRequired" => new(
                "NeedsDecision", "Needs identification",
                "The received file could not be matched to this book. Review the evidence under Security scans or choose a different copy.",
                ProviderCopyAlternatives.Open, ProgressCode: code),
            "SecurityCheckFailed" => NotUsed("Rejected", "The received file did not pass its checks."),
            RequestFormatProgress.FileRemovedCode => NotUsed("Removed", "The received file was removed."),
            "NoAcceptableCopy" or "AcquisitionRetrying" => NotUsed("Not used", "The received file was not acceptable."),
            // These say the format itself is being looked for again, which the lifecycle only says once no file of it is
            // in play (for example after a wrong copy was replaced). The old copy must not keep the others closed.
            RequestFormatLifecycle.AwaitingNextCheck or "AwaitingSource" or RequestFormatLifecycle.PolicyBlocked =>
                NotUsed("Not used", "The received file is no longer in use. This format is being looked for again."),
            "AwaitingPublishing" => Closed("Publishing", "Waiting to publish", "The file passed its checks and waits to be published."),
            "Publishing" => Closed("Publishing", "Publishing", "The file is being published to the family library."),
            "AwaitingLibraryVerification" => Closed(
                "Publishing", "Waiting for library", "Uploaded, and waiting to appear in the family library."),
            "PublishingNeedsAttention" => Closed(
                "PublishingFailed", "Publishing failed",
                "Retry publishing the file already received from Publishing activity. Nothing new is downloaded."),
            _ => new("Validating", "Validating", "The file was received and is being checked.",
                ProviderCopyAlternatives.Closed, ProgressCode: code ?? "SecurityScanInProgress")
        };
    }

    private static ProviderCopyStage Ended(string stage, string label, string explanation) =>
        new(stage, label, explanation, ProviderCopyAlternatives.Open, nameof(RequestFormatStatus.Cancelled));

    private static bool IsTerminal(ProviderAcquisitionJobLifecycleState state) => state is
        ProviderAcquisitionJobLifecycleState.Completed or ProviderAcquisitionJobLifecycleState.Failed or
        ProviderAcquisitionJobLifecycleState.Cancelled;
}

/// <summary>One chosen copy as the administrator's card shows it. A null fact was not reported.</summary>
public sealed record ProviderCopyView(
    Guid JobId,
    Guid RequestFormatId,
    RequestMediaType MediaType,
    string ProviderId,
    string ProviderName,
    string CandidateReference,
    ProviderCopyRelease? Release,
    ProviderCopyStage Stage,
    double? ProgressPercent,
    long? BytesCompleted,
    long? BytesTotal,
    DateTimeOffset? ApprovedAtUtc,
    DateTimeOffset? LastCheckedAtUtc,
    DateTimeOffset? NextCheckAtUtc,
    string? ObservedCost,
    DateTimeOffset? ObservedCostAtUtc,
    string? HoldMessage = null,
    DateTimeOffset? HoldSinceUtc = null,
    DateTimeOffset? WithdrawalTriedAtUtc = null,
    string? InspectionUri = null,
    Guid ExternalProviderId = default);
