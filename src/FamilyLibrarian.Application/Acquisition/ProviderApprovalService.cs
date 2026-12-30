using System.Security.Cryptography;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// An administrator's approval of one provider copy, and a request to check again (docs/04 §8c). It shows what the
/// provider offers and sends back the choice made, and knows nothing about what a cost or condition means. Only an
/// administrator's own action reaches here: no background service, assistant or message reply calls it.
/// </summary>
/// <remarks>
/// Before the provider is asked, the format is held, so no automatic download can start meanwhile. A definite refusal
/// puts the hold back as it was; an answer that never arrives leaves it, because the approval may have been applied,
/// until a later poll says otherwise.
/// </remarks>
public sealed class ProviderApprovalService(
    IProviderAcquisitionJobStore jobs,
    IExternalProviderStore providers,
    IExternalProviderClient client,
    ICredentialProtector protector,
    IRequestRepository requests,
    AcquisitionWorkflowGate workflows,
    IProviderJobEventStore eventStore,
    ProviderJobEventRecorder events,
    IAuditWriter audit,
    IClock clock,
    ISupervisedSearchStore searches)
{
    private static readonly TimeSpan UnknownOutcomePollDelay = TimeSpan.FromSeconds(15);

    private const string CheckedEvent = "checked";

    /// <summary>
    /// What each of a request's waiting provider jobs offers right now, read from the provider, and where each chosen
    /// copy stands. Reading creates, approves and starts nothing.
    /// </summary>
    public async Task<ProviderApprovalSummary> GetAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var all = await jobs.ListForRequestAsync(requestId, cancellationToken);
        var history = await eventStore.ListForRequestAsync(requestId, cancellationToken);
        var approvals = new List<ProviderApprovalView>();
        // A job just submitted for approval has no recorded interaction until its first poll, yet its offer can be read.
        foreach (var job in (await jobs.ListWaitingForInteractionAsync(cancellationToken))
                     .Where(job => job.RequestId == requestId)
                     .Concat(all.Where(job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting &&
                         job.InteractionType is null && job.ReviewedReleaseJson is not null))
                     .Where(job => job.ProviderJobId is not null && !job.IsWithdrawalPending)
                     .DistinctBy(job => job.Id))
        {
            var provider = await providers.FindAsync(job.ExternalProviderId, cancellationToken);
            if (provider is null || !ProviderInteractionFeatures.SupportsApprovalControl(provider))
            {
                continue;
            }

            var status = await ReadStatusAsync(provider, Unprotect(provider), job, cancellationToken);
            await KeepAccountAsync(job, provider, status, cancellationToken);
            approvals.Add(await ToViewAsync(job, provider, status, cancellationToken));
        }

        return new(approvals, history, await ListCopiesAsync(requestId, all, approvals, history, cancellationToken));
    }

    /// <summary>
    /// The account beside a card follows the status the card was just built from, without waiting for the next poll.
    /// Only a change is written, from a fresh read taken under the job's command lock so that an older report never
    /// replaces a newer one. Nothing else about the job is applied here.
    /// </summary>
    private async Task KeepAccountAsync(
        ProviderAcquisitionJob job, ExternalProvider provider, ExternalProviderJobStatus? status,
        CancellationToken cancellationToken)
    {
        if (status is null || string.Equals(status.AccountId, job.ProviderAccountId, StringComparison.Ordinal))
        {
            return;
        }

        using var reservation = await ProviderJobCommandLock.AcquireAsync(job.Id, cancellationToken);
        if (await jobs.FindAsync(job.Id, cancellationToken) is not { } tracked ||
            !await jobs.ReloadAsync(tracked, cancellationToken))
        {
            return;
        }

        // A read that fails now leaves the account unnamed, which only withholds its information.
        var latest = await ReadStatusAsync(provider, Unprotect(provider), tracked, cancellationToken);
        tracked.RecordProviderAccount(latest?.AccountId, clock.UtcNow);
        await jobs.SaveChangesAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<ProviderCopyView>> ListCopiesAsync(
        Guid requestId, IReadOnlyList<ProviderAcquisitionJob> all, IReadOnlyList<ProviderApprovalView> approvals,
        IReadOnlyList<ProviderJobEventRecord> history, CancellationToken cancellationToken)
    {
        var withEvents = history.Select(record => record.ProviderAcquisitionJobId).ToHashSet();
        var chosen = ProviderCopyCards.Select(
            all.Where(job => job.NextPollAtUtc is not null || job.LocalAcquisitionJobId is not null ||
                ProviderCopyCards.IsApprovalCopy(job, withEvents.Contains(job.Id))));
        if (chosen.Count == 0 || await requests.FindAdminViewAsync(requestId, cancellationToken) is not { } request)
        {
            return [];
        }

        var current = await jobs.ListCurrentAcquisitionsAsync(
            chosen.Select(job => job.RequestFormatId).Distinct().ToArray(), cancellationToken);
        // The release as approved keeps no link; the search that offered it still holds the source's record page.
        var offered = await searches.ListForRequestAsync(requestId, cancellationToken);
        var copies = new List<ProviderCopyView>();
        foreach (var job in chosen)
        {
            if (request.Request.Formats.FirstOrDefault(format => format.Id == job.RequestFormatId) is not { } format)
            {
                continue;
            }

            var live = approvals.FirstOrDefault(approval => approval.JobId == job.Id);
            var file = job.LocalAcquisitionJobId is { } local && current.TryGetValue(format.Id, out var newest) &&
                newest.JobId == local ? newest : null;
            var stage = ProviderCopyCards.Describe(job, format, file is not null, live, file?.FileDiscarded == true);
            var provider = await providers.FindAsync(job.ExternalProviderId, cancellationToken);
            var events = history.Where(record => record.ProviderAcquisitionJobId == job.Id).ToArray();
            // A check attempt and a cost reading are separate facts: a failed or refused check moves only the first. The
            // status just read is included, since its newest events may not have been recorded by a poll yet.
            var lastChecked = events.Where(record => record.Type == CheckedEvent).Select(record => record.OccurredAtUtc)
                .Concat((live?.Events ?? []).Where(entry => entry.Type == CheckedEvent).Select(entry => entry.AtUtc))
                .Select(at => (DateTimeOffset?)at)
                .Max();
            var readings = events
                .Select(record => (Summary: record.ObservedCostSummary, ReadAt: record.ObservedCostAtUtc, record.OccurredAtUtc))
                .Concat((live?.Events ?? []).Select(entry =>
                    (Summary: entry.ObservedCost?.Summary, ReadAt: entry.ObservedCost?.ObservedAtUtc, OccurredAtUtc: entry.AtUtc)))
                .Where(reading => !string.IsNullOrWhiteSpace(reading.Summary))
                .ToArray();
            // A reading the source timed is shown at that time. Only when it timed none is the newest report shown, with
            // no time claimed for it.
            var observed = readings.OrderByDescending(reading => reading.ReadAt.HasValue)
                .ThenByDescending(reading => reading.ReadAt ?? reading.OccurredAtUtc)
                .FirstOrDefault();
            var held = live?.Authorization is { State: ProviderAuthorizationState.Active or ProviderAuthorizationState.Uncertain }
                ? live.Authorization.Hold
                : null;
            copies.Add(new ProviderCopyView(
                job.Id, job.RequestFormatId, format.MediaType, job.ProviderId, provider?.DisplayName ?? job.ProviderId,
                job.CandidateReference, ProviderCopyRelease.Parse(job.ReviewedReleaseJson), stage,
                job.ProgressPercent, job.ProgressBytesCompleted, job.ProgressBytesTotal,
                live?.Authorization?.ApprovedAtUtc ??
                    events.Where(record => record.Type == "approved").Max(record => (DateTimeOffset?)record.OccurredAtUtc),
                lastChecked,
                live?.NextCheckAtUtc,
                observed.Summary, observed.ReadAt,
                held is null ? null : held.Code is null ? "Held, reason not readable." : held.Message,
                held?.SinceUtc,
                stage.CanRetryWithdrawal ? job.WithdrawalLastAttemptAtUtc : null,
                offered
                    .Where(search => search.RequestFormatId == job.RequestFormatId &&
                        search.ExternalProviderId == job.ExternalProviderId)
                    .SelectMany(search => RestrictedCopyGate.ReadCandidates(search.CandidatesJson))
                    .FirstOrDefault(candidate => candidate.ProviderResultId == job.CandidateReference)?.InspectionUri,
                job.ExternalProviderId));
        }

        return copies;
    }

    public async Task<ProviderApprovalCommandOutcome> ApproveAsync(
        Guid jobId, ProviderApprovalRequest choice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var job = await jobs.FindAsync(jobId, cancellationToken);
        if (job is null)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.NotFound);
        }

        // One command per job at a time, so a double click cannot send an approval twice, and the background poll
        // cannot apply a status read before the approval over the hold set for it.
        using var reservation = await ProviderJobCommandLock.AcquireAsync(job.Id, cancellationToken);
        await jobs.ReloadAsync(job, cancellationToken);
        // Nothing needs this copy any more and it is being withdrawn: an approval now would only race the cancellation.
        if (job.IsWithdrawalPending)
        {
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.NotWaiting, "This copy is being withdrawn because nothing needs it any more.");
        }

        var provider = await FindApprovalProviderAsync(job, cancellationToken);
        if (provider is null)
        {
            return ProviderApprovalCommandOutcome.Of(job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting
                ? ProviderApprovalOutcome.Unsupported
                : ProviderApprovalOutcome.NotWaiting);
        }

        var apiKey = Unprotect(provider);
        var current = await ReadStatusAsync(provider, apiKey, job, cancellationToken);
        if (current is null)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.ProviderUnavailable);
        }

        if (current.State != ProviderAcquisitionJobLifecycleState.Waiting ||
            ProviderApprovalTerms.Usable(current.Interaction?.Approval, current.Authorization).Offer is not { } offer)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.NotWaiting, view: await ToViewAsync(job, provider, current, cancellationToken));
        }

        // What the administrator saw must be what is still on offer: the provider changes the offer id whenever the
        // item, a cost, a warning or the actions change.
        if (!string.Equals(offer.OfferId, choice.OfferId, StringComparison.Ordinal))
        {
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.OfferChanged, "What this source offers changed. Review it again before approving.",
                view: await ToViewAsync(job, provider, current, cancellationToken));
        }

        var action = offer.Actions.FirstOrDefault(candidate => string.Equals(candidate.Id, choice.ActionId, StringComparison.Ordinal));
        if (action is null)
        {
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.ActionNotOffered, "That choice is not on offer.",
                view: await ToViewAsync(job, provider, current, cancellationToken));
        }

        if (!choice.Confirmed)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.ConfirmationRequired, "Confirm before approving.");
        }

        if (action.Acknowledgement is not null && !choice.Acknowledged)
        {
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.AcknowledgementRequired, "Accept the statement for this choice before approving.");
        }

        var previousHold = (job.FormatHold, job.FormatHoldExpiresAtUtc);
        using (await DirectAcquisitionService.ExternalSubmissionLock.AcquireAsync(job.RequestFormatId, cancellationToken))
        {
            if (await FindBlockAsync(job, cancellationToken) is { } block)
            {
                return ProviderApprovalCommandOutcome.Of(
                    ProviderApprovalOutcome.Blocked, Describe(block), view: await ToViewAsync(job, provider, current, cancellationToken));
            }

            // Held before the provider is asked, so a download that starts meanwhile is deferred rather than racing it.
            job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, clock.UtcNow);
            await jobs.SaveChangesAsync(cancellationToken);
        }

        await audit.WriteAsync(
            AuditActions.ProviderApprovalRequested, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
            ChoiceDetail(job, choice, action), cancellationToken);

        ProviderApprovalResult result;
        try
        {
            result = await client.ApproveAcquireAsync(provider.BaseUrl, apiKey, job.ProviderJobId!, choice, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or TaskCanceledException or TimeoutException or ExternalProviderProtocolException)
        {
            // Not known to have been applied, so it is assumed it may have been: the hold stays until a poll settles it,
            // and that poll is brought forward rather than left to the job's usual pace.
            job.Reschedule(clock.UtcNow.Add(UnknownOutcomePollDelay), clock.UtcNow);
            await jobs.SaveChangesAsync(cancellationToken);
            await audit.WriteAsync(
                AuditActions.ProviderApprovalOutcomeUnknown, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
                new { job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, choice.OfferId, choice.ActionId },
                cancellationToken);
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.Unknown,
                action.Acknowledges is null
                    ? "The source did not answer. The approval may have been applied, so nothing else starts for this format " +
                      "until the source says. Refresh in a moment."
                    : "The source did not answer. The confirmation may have been applied. Your approval and its terms are " +
                      "unchanged, and nothing else starts for this format until the source says. Refresh in a moment.");
        }

        if (result.Kind == ProviderApprovalResultKind.Applied && result.Status is { } applied)
        {
            ProviderJobStatusApplier.Apply(job, applied, clock);
            await jobs.SaveChangesAsync(cancellationToken);
            await events.RecordAsync(job, applied, cancellationToken);
            await audit.WriteAsync(
                AuditActions.ProviderApprovalApplied, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
                new { job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, choice.OfferId, choice.ActionId }, cancellationToken);
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.Applied, view: await ToViewAsync(job, provider, applied, cancellationToken));
        }

        // Not applied: the format is held no longer than it was.
        job.RecordFormatHold(previousHold.FormatHold, previousHold.FormatHoldExpiresAtUtc, clock.UtcNow);
        await jobs.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(
            AuditActions.ProviderApprovalRefused, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
            new { job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, choice.OfferId, choice.ActionId, result.Code },
            cancellationToken);
        return new(
            result.Kind == ProviderApprovalResultKind.Throttled ? ProviderApprovalOutcome.Throttled : ProviderApprovalOutcome.Refused,
            result.Message ?? "The source did not accept this approval.", result.Code, result.RetryAfterSeconds,
            await ToViewAsync(job, provider, cancellationToken));
    }

    public async Task<ProviderApprovalCommandOutcome> CheckAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await jobs.FindAsync(jobId, cancellationToken);
        if (job is null)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.NotFound);
        }

        using var reservation = await ProviderJobCommandLock.AcquireAsync(job.Id, cancellationToken);
        await jobs.ReloadAsync(job, cancellationToken);
        // Nothing needs this copy any more and it is being withdrawn: an approval now would only race the cancellation.
        if (job.IsWithdrawalPending)
        {
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.NotWaiting, "This copy is being withdrawn because nothing needs it any more.");
        }

        var provider = await FindApprovalProviderAsync(job, cancellationToken);
        if (provider is null)
        {
            return ProviderApprovalCommandOutcome.Of(job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting
                ? ProviderApprovalOutcome.Unsupported
                : ProviderApprovalOutcome.NotWaiting);
        }

        var apiKey = Unprotect(provider);
        var current = await ReadStatusAsync(provider, apiKey, job, cancellationToken);
        if (current is null)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.ProviderUnavailable);
        }

        if (current.State != ProviderAcquisitionJobLifecycleState.Waiting)
        {
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.NotWaiting, view: await ToViewAsync(job, provider, current, cancellationToken));
        }

        if (current.Interaction?.Check is not { Available: true })
        {
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.Refused, "The source is not offering a check right now.",
                view: await ToViewAsync(job, provider, current, cancellationToken));
        }

        await audit.WriteAsync(
            AuditActions.ProviderCheckRequested, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
            new { job.Id, job.RequestId, job.RequestFormatId, job.ProviderId }, cancellationToken);
        ProviderApprovalResult result;
        try
        {
            result = await client.CheckAcquireAsync(provider.BaseUrl, apiKey, job.ProviderJobId!, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or TaskCanceledException or TimeoutException or ExternalProviderProtocolException)
        {
            // A check changes nothing here, so there is nothing to keep assuming.
            return ProviderApprovalCommandOutcome.Of(ProviderApprovalOutcome.ProviderUnavailable);
        }

        if (result.Kind == ProviderApprovalResultKind.Applied && result.Status is { } checkedStatus)
        {
            ProviderJobStatusApplier.Apply(job, checkedStatus, clock);
            await jobs.SaveChangesAsync(cancellationToken);
            await events.RecordAsync(job, checkedStatus, cancellationToken);
            return ProviderApprovalCommandOutcome.Of(
                ProviderApprovalOutcome.Applied, view: await ToViewAsync(job, provider, checkedStatus, cancellationToken));
        }

        return new(
            result.Kind == ProviderApprovalResultKind.Throttled ? ProviderApprovalOutcome.Throttled : ProviderApprovalOutcome.Refused,
            result.Message ?? "The source did not check now.", result.Code, result.RetryAfterSeconds,
            await ToViewAsync(job, provider, cancellationToken));
    }

    /// <summary>Why this job may not be approved now, or null. The conditions of docs/02 and the plan's section 4.3.</summary>
    internal async Task<ApprovalBlock?> FindBlockAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(job.RequestId, cancellationToken);
        var format = request?.Formats.FirstOrDefault(candidate => candidate.Id == job.RequestFormatId);
        if (request is null || format is null || format.Status != RequestFormatStatus.Requested ||
            request.Status is not (RequestStatus.PendingAcquisition or RequestStatus.NeedsReview))
        {
            return ApprovalBlock.NotWanted;
        }

        if (await workflows.IsPausedAsync(cancellationToken))
        {
            return ApprovalBlock.QueuePaused;
        }

        if (await requests.HasAcquiredArtifactAsync(job.RequestFormatId, cancellationToken))
        {
            return ApprovalBlock.CopyReceived;
        }

        var others = (await jobs.ListActiveForFormatAsync(job.RequestFormatId, cancellationToken))
            .Where(other => other.Id != job.Id)
            .ToArray();
        if (others.Any(other => other.LifecycleState is ProviderAcquisitionJobLifecycleState.Queued
                or ProviderAcquisitionJobLifecycleState.Running))
        {
            return ApprovalBlock.AnotherDownload;
        }

        if (others.Any(other => other.IsWithdrawalPending || other.HoldsFormat(clock.UtcNow)))
        {
            return ApprovalBlock.AnotherApproval;
        }

        // A search, a built-in download or staging in this process: it would start, or finish, around the approval.
        return workflows.IsLeased(job.RequestFormatId) ? ApprovalBlock.Busy : null;
    }

    private static string Describe(ApprovalBlock block) => block switch
    {
        ApprovalBlock.QueuePaused => "The acquisition queue is paused. Resume it before approving.",
        ApprovalBlock.AnotherDownload =>
            "Another copy of this format is downloading. Approve once it ends, or cancel it first.",
        ApprovalBlock.CopyReceived => "A copy of this format has already been received.",
        ApprovalBlock.AnotherApproval => "Another copy of this format is already approved.",
        ApprovalBlock.Busy => "Something else is working on this format right now. Try again shortly.",
        _ => "This request no longer needs a copy of this format."
    };

    private async Task<ProviderApprovalView> ToViewAsync(
        ProviderAcquisitionJob job, ExternalProvider provider, CancellationToken cancellationToken) =>
        await ToViewAsync(job, provider, await ReadStatusAsync(provider, Unprotect(provider), job, cancellationToken), cancellationToken);

    private async Task<ProviderApprovalView> ToViewAsync(
        ProviderAcquisitionJob job, ExternalProvider provider, ExternalProviderJobStatus? status,
        CancellationToken cancellationToken)
    {
        if (status is null)
        {
            return new(job.Id, job.RequestId, job.RequestFormatId, provider.DisplayName, null, null, null, null, null, null,
                null, false, "The source cannot be reached right now.", true, ProviderId: provider.ProviderId);
        }

        var (offer, ceilingMissing) = ProviderApprovalTerms.Usable(status.Interaction?.Approval, status.Authorization);
        var block = status.State == ProviderAcquisitionJobLifecycleState.Waiting && offer is { Actions.Count: > 0 }
            ? await FindBlockAsync(job, cancellationToken)
            : null;
        var canApprove = status.State == ProviderAcquisitionJobLifecycleState.Waiting && offer is { Actions.Count: > 0 } && block is null;
        return new(
            job.Id, job.RequestId, job.RequestFormatId, provider.DisplayName, status.Phase, status.Interaction?.Message,
            offer, status.Interaction?.Link, status.Interaction?.NextCheckAtUtc, status.Interaction?.Check,
            status.Authorization, canApprove, block is { } reason ? Describe(reason) : null, false,
            ceilingMissing
                ? "A choice that allows a counted download is not offered: the source did not state the most it may count."
                : null,
            status.Events, provider.ProviderId);
    }

    private async Task<ExternalProvider?> FindApprovalProviderAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        if (job.LifecycleState != ProviderAcquisitionJobLifecycleState.Waiting || job.ProviderJobId is null)
        {
            return null;
        }

        var provider = await providers.FindAsync(job.ExternalProviderId, cancellationToken);
        return provider is { IsEnabled: true } && ProviderInteractionFeatures.SupportsApprovalControl(provider) ? provider : null;
    }

    private string? Unprotect(ExternalProvider provider) =>
        provider.HasApiKey
            ? protector.Unprotect(ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
            : null;

    private async Task<ExternalProviderJobStatus?> ReadStatusAsync(
        ExternalProvider provider, string? apiKey, ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetAcquireStatusAsync(provider.BaseUrl, apiKey, job.ProviderJobId!, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or TaskCanceledException or TimeoutException
                or ExternalProviderProtocolException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>What the administrator chose and what they were shown, as the provider stated it.</summary>
    private static object ChoiceDetail(ProviderAcquisitionJob job, ProviderApprovalRequest choice, ProviderApprovalAction action) => new
    {
        job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, choice.OfferId, choice.ActionId,
        choice.Confirmed, choice.Acknowledged, action.AllowsCost,
        ShownCostState = action.Cost?.State.ToString(), ShownCost = action.Cost?.Summary, action.Warnings,
        Acknowledgement = action.Acknowledgement, action.MaxCostBytes, action.Acknowledges
    };
}

/// <summary>Why an approval is refused before the provider is asked.</summary>
internal enum ApprovalBlock
{
    NotWanted,
    QueuePaused,
    CopyReceived,
    AnotherDownload,
    AnotherApproval,
    Busy
}

public static class ProviderJobStatusApplier
{
    /// <summary>
    /// Keeps a job in step with the status its provider just reported, including what it holds. A command answers with the
    /// job's current status, which may already be terminal. That is not applied here: ending a job has consequences (a
    /// finished copy is fetched, validated and delivered; an ended one is recorded, released and announced) that belong
    /// to the poller alone, so a terminal report leaves the job open and due, and the poller reads it and processes it
    /// once, as it would have had the job been polled instead.
    /// </summary>
    public static void Apply(ProviderAcquisitionJob job, ExternalProviderJobStatus status, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(status);
        job.RecordProviderAccount(status.AccountId, clock.UtcNow);
        if (status.State is ProviderAcquisitionJobLifecycleState.Completed or ProviderAcquisitionJobLifecycleState.Failed
            or ProviderAcquisitionJobLifecycleState.Cancelled)
        {
            LeaveTerminalReportToThePoller(job, status, clock);
            return;
        }

        // A wait that has just paused is announced, which belongs to the poller too: leave it to notice the change.
        if (status.State == ProviderAcquisitionJobLifecycleState.Waiting && ProviderJobPause.IsPaused(status.Phase) &&
            !ProviderJobPause.IsPaused(job.Phase))
        {
            ProviderFormatHolds.Apply(job, status, clock.UtcNow);
            job.Reschedule(clock.UtcNow, clock.UtcNow);
            return;
        }

        job.ApplyStatus(
            status.State, status.Phase, status.Interaction?.Type, status.Interaction?.Message,
            status.Interaction?.ExpiresAtUtc, status.Interaction?.ResumeSupported, status.Interaction?.ActionUrl,
            status.Progress?.Percent, status.Progress?.BytesCompleted, status.Progress?.BytesTotal, status.Progress?.Message,
            status.State is ProviderAcquisitionJobLifecycleState.Completed or ProviderAcquisitionJobLifecycleState.Cancelled
                ? null
                : clock.UtcNow.AddSeconds(status.PollAfterSeconds ?? 2),
            clock.UtcNow);
        ProviderFormatHolds.Apply(job, status, clock.UtcNow);
    }

    private static void LeaveTerminalReportToThePoller(ProviderAcquisitionJob job, ExternalProviderJobStatus status, IClock clock)
    {
        if (job.LifecycleState is ProviderAcquisitionJobLifecycleState.Completed or ProviderAcquisitionJobLifecycleState.Failed
            or ProviderAcquisitionJobLifecycleState.Cancelled)
        {
            return;
        }

        // The poller's own rule, decided before anything else: an ended job whose authorization is uncertain contradicts
        // itself, so the format stays held and the job stays open, polled at the source's pace until it settles.
        if (status.State is ProviderAcquisitionJobLifecycleState.Failed or ProviderAcquisitionJobLifecycleState.Cancelled &&
            status.Authorization?.State == ProviderAuthorizationState.Uncertain)
        {
            job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, clock.UtcNow);
            job.Reschedule(clock.UtcNow.AddSeconds(Math.Clamp(status.PollAfterSeconds ?? 60, 30, 300)), clock.UtcNow);
            return;
        }

        // Whatever the format is held by stays until the poller ends the job, which releases it.
        job.Reschedule(clock.UtcNow, clock.UtcNow);
    }
}

public enum ProviderApprovalOutcome
{
    Applied,

    /// <summary>No answer. The approval may have been applied.</summary>
    Unknown,

    /// <summary>The provider definitely did not apply it.</summary>
    Refused,
    Throttled,

    /// <summary>A rule of Family Librarian's own: nothing was sent to the provider.</summary>
    Blocked,
    OfferChanged,
    ActionNotOffered,
    ConfirmationRequired,
    AcknowledgementRequired,
    NotFound,
    NotWaiting,
    Unsupported,
    ProviderUnavailable
}

public sealed record ProviderApprovalCommandOutcome(
    ProviderApprovalOutcome Outcome,
    string? Message = null,
    string? Code = null,
    int? RetryAfterSeconds = null,
    ProviderApprovalView? View = null)
{
    internal static ProviderApprovalCommandOutcome Of(
        ProviderApprovalOutcome outcome, string? message = null, ProviderApprovalView? view = null) =>
        new(outcome, message, View: view);
}

/// <summary>One waiting job as its provider describes it now. Every word of it is the provider's.</summary>
public sealed record ProviderApprovalView(
    Guid JobId,
    Guid RequestId,
    Guid RequestFormatId,
    string ProviderName,
    string? Phase,
    string? Message,
    ProviderApprovalOffer? Offer,
    ProviderActionLink? Link,
    DateTimeOffset? NextCheckAtUtc,
    ProviderCheckOffer? Check,
    ProviderAuthorization? Authorization,
    bool CanApprove,
    string? CannotApproveReason,
    bool Unreachable,
    string? WithheldReason = null,
    IReadOnlyList<ProviderJobEvent>? Events = null,
    string ProviderId = "");

public sealed record ProviderApprovalSummary(
    IReadOnlyList<ProviderApprovalView> Approvals, IReadOnlyList<ProviderJobEventRecord> History,
    IReadOnlyList<ProviderCopyView> Copies);
