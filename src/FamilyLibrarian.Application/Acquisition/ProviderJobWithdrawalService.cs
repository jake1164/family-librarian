using System.Net;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;

namespace FamilyLibrarian.Application.Acquisition;

public enum ProviderWithdrawalRetryOutcome
{
    NotFound,
    NotPending,
    Scheduled
}

/// <summary>
/// Withdraws Family Librarian's claim on a provider job once nothing needs it, durably and without losing track of
/// what the provider actually did. The intent is a field on the job itself and the existing background poller carries it
/// out, so it survives a restart or an unreachable provider and is retried, idempotently, until the provider answers.
/// </summary>
/// <remarks>
/// <para>
/// Approval stays active until Family Librarian says otherwise: nothing here expires, polls for liveness or leases demand.
/// Only an explicit loss of demand (the last participant for that media type leaving, the request being closed, another
/// copy fulfilling the format) starts a withdrawal, and only for jobs Family Librarian created. A job made in the
/// provider's own interface is never touched, and approving a Family Librarian job there does not change who owns it.
/// </para>
/// <para>
/// A withdrawal never recalls an add that was already sent. The provider's own report decides the outcome: a job it has
/// ended with no add in doubt is cancelled here; one whose add was sent, or that already finished, keeps going through
/// ordinary processing; one whose add cannot be ruled out stays pending, still holding its format so no competing
/// acquisition starts. Requesting a cancellation, or a timeout, releases nothing.
/// </para>
/// </remarks>
public sealed class ProviderJobWithdrawalService(
    IProviderAcquisitionJobStore jobs,
    IExternalProviderStore providers,
    IExternalProviderClient client,
    ICredentialProtector protector,
    IAuditWriter audit,
    IClock clock,
    ProviderInteractionClaimService? claims = null)
{
    private const int SweepBatchSize = 50;
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Finds unfinished jobs whose format nobody wants and records the withdrawal. Derived from the stored participant,
    /// request and format rows, so a lost event, a crash between a request change and this pass, or a change made any
    /// other way is still found.
    /// </summary>
    public async Task<int> RecordForUndemandedAsync(CancellationToken cancellationToken)
    {
        var recorded = new List<ProviderJobWithoutDemand>();
        foreach (var item in await jobs.ListWithoutDemandAsync(SweepBatchSize, cancellationToken))
        {
            if (item.Job.RequestWithdrawal(item.Reason, clock.UtcNow))
            {
                recorded.Add(item);
            }
        }

        if (recorded.Count == 0)
        {
            return 0;
        }

        await jobs.SaveChangesAsync(cancellationToken);
        foreach (var item in recorded)
        {
            await AuditRecordedAsync(item.Job, cancellationToken);
        }

        return recorded.Count;
    }

    /// <summary>Records a withdrawal the caller already knows about, e.g. the format was just fulfilled elsewhere.</summary>
    public async Task<bool> RequestAsync(
        ProviderAcquisitionJob job, ProviderJobWithdrawalReason reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!job.RequestWithdrawal(reason, clock.UtcNow))
        {
            return false;
        }

        await jobs.SaveChangesAsync(cancellationToken);
        await AuditRecordedAsync(job, cancellationToken);
        return true;
    }

    /// <summary>
    /// One pass at a pending withdrawal of a job the provider already knows. The caller holds the job's command
    /// reservation and has just re-read it. Asks the provider to stop, then reads what it reports: that report, never the
    /// request, decides the outcome.
    /// </summary>
    public async Task ProcessAsync(
        ProviderAcquisitionJob job, Domain.Providers.ExternalProvider provider, string? apiKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(provider);
        if (!job.IsWithdrawalPending || job.ProviderJobId is not { } providerJobId)
        {
            return;
        }

        var now = clock.UtcNow;
        // Whether the add was already in doubt before this pass. An answer that does not resolve that doubt cannot settle it.
        var wasUncertain = job.FormatHold == ProviderJobFormatHold.Unconfirmed;
        var cancelReachedProvider = true;
        try
        {
            await client.CancelAcquireAsync(provider.BaseUrl, apiKey, providerJobId, cancellationToken);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            // The cancellation may or may not have arrived; the status read below is what tells.
            cancelReachedProvider = false;
        }

        ExternalProviderJobStatus status;
        try
        {
            status = await client.GetAcquireStatusAsync(provider.BaseUrl, apiKey, providerJobId, cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            if (wasUncertain)
            {
                // A job that cannot be found says nothing about whether the add it may have made happened. The intent and
                // the format hold are kept until the source can say.
                await RetryLaterAsync(
                    job, "The source answered 404 for this job, which does not say whether the add happened; the " +
                    "withdrawal and the format hold are kept.", BackOff(job.WithdrawalAttempts + 1), cancellationToken);
                return;
            }

            // No add was in doubt and the provider has no such job: nothing is left to cancel.
            await SettleCancelledAsync(job, "The source answered that it no longer has this job (404).", release: false, cancellationToken);
            return;
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            await RetryLaterAsync(
                job, cancelReachedProvider
                    ? "The source could not be reached to confirm the cancellation."
                    : "The source could not be reached; the cancellation was not confirmed.",
                BackOff(job.WithdrawalAttempts + 1), cancellationToken);
            return;
        }

        var authorization = status.Authorization?.State;
        var evidence = Describe(status, authorization);

        // A report that does not resolve a known doubt leaves it exactly as it was. Only an `ended` authorization says the
        // add never happened, and only `submitted` (or a finished job) that it did. An ended job with no, `none` or `active`
        // authorization, and a live one with none or `none`, say neither: silence must not erase the doubt or the hold.
        if (wasUncertain && IsInconclusive(status, authorization))
        {
            await RetryLaterAsync(
                job, evidence + " The earlier doubt about the add is not resolved.", BackOff(job.WithdrawalAttempts + 1),
                cancellationToken);
            return;
        }

        // Keep the format hold in step with what the provider just said, so an add in doubt keeps blocking a competitor.
        ProviderFormatHolds.Apply(job, status, now);

        switch (status.State)
        {
            case ProviderAcquisitionJobLifecycleState.Completed:
                // Finished before the withdrawal could matter. It is received and checked like any other copy.
                await SettleNotRecalledAsync(job, evidence, cancellationToken);
                return;

            case ProviderAcquisitionJobLifecycleState.Cancelled or ProviderAcquisitionJobLifecycleState.Failed:
                if (authorization == ProviderAuthorizationState.Uncertain)
                {
                    // Ended and uncertain contradict each other: the add may have happened. Nothing is decided yet.
                    await RetryLaterAsync(job, evidence, Clamp(status.PollAfterSeconds, 60, 30, 300), cancellationToken);
                    return;
                }

                if (authorization == ProviderAuthorizationState.Submitted)
                {
                    await SettleNotRecalledAsync(job, evidence, cancellationToken);
                    return;
                }

                await SettleCancelledAsync(job, evidence, release: true, cancellationToken);
                return;
        }

        if (authorization == ProviderAuthorizationState.Submitted)
        {
            // Handed to the downloader before the cancellation landed. It cannot be recalled; it is reconciled.
            await SettleNotRecalledAsync(job, evidence, cancellationToken);
            return;
        }

        // Still queued, running or waiting: the cancellation has not taken effect yet, or the add is in doubt. Either
        // way the provider's own answer is awaited and the format stays held.
        var delay = authorization == ProviderAuthorizationState.Uncertain
            ? Clamp(status.PollAfterSeconds, 60, 30, 300)
            : Clamp(status.PollAfterSeconds, 10, 5, 60);
        await RetryLaterAsync(job, evidence, delay, cancellationToken);
    }

    /// <summary>
    /// The provider no longer exists in Family Librarian, so nothing can confirm anything. The job ends here, and the
    /// evidence says why.
    /// </summary>
    public async Task AbandonAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!job.IsWithdrawalPending)
        {
            return;
        }

        if (job.FormatHold == ProviderJobFormatHold.Unconfirmed || job.ProviderJobId is null)
        {
            // With the source gone, nothing can say whether the add it may have made happened. A job with no provider id
            // may be a request whose response was lost, so it is as uncertain as one already known to be: the hold is
            // established and saved now, even though no recovery pass ever ran, and ending the job here would release the
            // format on a guess. The intent and the hold stay until the source is registered again.
            job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, clock.UtcNow);
            await RetryLaterAsync(
                job, "The source was removed, so the earlier doubt about the add cannot be resolved; the withdrawal and " +
                "the format hold are kept.", LongestRetryDelay, cancellationToken);
            return;
        }

        job.SettleWithdrawalAbandoned("The source was removed before it confirmed the cancellation.", clock.UtcNow);
        await FinishAsync(job, cancellationToken);
    }

    /// <summary>
    /// One pass at a pending withdrawal of a job Family Librarian never learned the provider's id for (the response to
    /// its request was lost). The ordinary request is never sent again: it can create a job for a copy nobody needs. The
    /// provider's recovery operation, keyed to the saved request's own idempotency key, is used instead, and only a
    /// conclusive answer settles anything. Meanwhile the original request may have been accepted, so the format stays held.
    /// The caller holds the job's submission reservation and has just re-read it.
    /// </summary>
    public async Task RecoverAsync(
        ProviderAcquisitionJob job, Domain.Providers.ExternalProvider provider, string? apiKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(provider);
        if (!job.IsWithdrawalPending)
        {
            return;
        }

        if (job.ProviderJobId is not null)
        {
            await ProcessAsync(job, provider, apiKey, cancellationToken);
            return;
        }

        // The original request may have been accepted, and possibly started: nothing else starts for this format yet.
        var holdBeforeRecovery = job.FormatHold;
        job.RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, clock.UtcNow);

        // What the source is, now: its live manifest says whether it can withdraw a key and which instance answers.
        ExternalProviderManifest manifest;
        try
        {
            manifest = await client.GetManifestAsync(provider.BaseUrl, apiKey, cancellationToken);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            await RetryLaterAsync(
                job, "The source could not be reached to withdraw the lost request; it is kept and the format stays held.",
                BackOff(job.WithdrawalAttempts + 1), cancellationToken);
            return;
        }

        if (!ProviderInteractionFeatures.SupportsAcquireWithdrawal(manifest.Capabilities.Features))
        {
            await RetryLaterAsync(job, CannotWithdrawYet, LongestRetryDelay, cancellationToken);
            return;
        }

        ExternalProviderAcquireWithdrawal withdrawal;
        try
        {
            withdrawal = await client.WithdrawAcquireAsync(provider.BaseUrl, apiKey, job.IdempotencyKey, cancellationToken);
        }
        catch (NotSupportedException)
        {
            await RetryLaterAsync(job, CannotWithdrawYet, LongestRetryDelay, cancellationToken);
            return;
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            // Unreachable, timed out, an unexpected status, or an answer that cannot be read: nothing is concluded.
            await RetryLaterAsync(
                job, "The source gave no usable answer to withdraw the lost request; it is kept and the format stays held.",
                BackOff(job.WithdrawalAttempts + 1), cancellationToken);
            return;
        }

        if (withdrawal.JobId is { } acceptedJobId)
        {
            // The source did accept the original request. From here it is the same job as any other, reconciled by what
            // the source reports for it (cancel, then status and authorization), never by the answer that named it.
            var now = clock.UtcNow;
            job.RecordSubmission(acceptedJobId, ProviderAcquisitionJobLifecycleState.Running, now, now);
            if (holdBeforeRecovery != ProviderJobFormatHold.Unconfirmed)
            {
                // The precaution above only covered the time the job was unknown. A job the source now names is judged by
                // what it reports for itself: an authorization of `uncertain` or `submitted` keeps the doubt, but a job with
                // none (a source with no restricted add to doubt) is not held forever on a guess.
                job.RecordFormatHold(holdBeforeRecovery, null, now);
            }

            await jobs.SaveChangesAsync(cancellationToken);
            await ProcessAsync(job, provider, apiKey, cancellationToken);
            return;
        }

        // 204: the key is closed and the source holds no receipt of accepting it. That proves nothing was accepted only if
        // the original request left a receipt (it announced acquire-withdrawal), the same instance answers, and the
        // source's history is not in doubt. A matching instance id alone does not show a database was never restored.
        var unresolved = ContinuityGap(job, provider, manifest);
        if (unresolved is not null)
        {
            await RetryLaterAsync(
                job, "The source closed the key but reported no job, and that cannot be relied on: " + unresolved +
                " The withdrawal and the format hold are kept.", LongestRetryDelay, cancellationToken);
            return;
        }

        await SettleCancelledAsync(
            job, "The source closed the key and holds no record of accepting it (an opted-in request to the same instance).",
            release: false, cancellationToken);
    }

    private const string CannotWithdrawYet =
        "The source cannot yet withdraw a lost request without creating work. The saved request is kept and nothing is " +
        "sent again; the format stays held.";

    /// <summary>Why a "no job" answer cannot prove the original request never arrived; null when it can.</summary>
    private static string? ContinuityGap(ProviderAcquisitionJob job, Domain.Providers.ExternalProvider provider, ExternalProviderManifest manifest)
    {
        if (!job.AcquireWithdrawalOptIn)
        {
            return "the request was sent before it could be recorded at the source (a legacy submission).";
        }

        if (string.IsNullOrWhiteSpace(job.ProviderInstanceId) || string.IsNullOrWhiteSpace(manifest.InstanceId))
        {
            return "the source's instance was not identified when the request was sent, or is not identified now.";
        }

        if (!string.Equals(job.ProviderInstanceId, manifest.InstanceId, StringComparison.Ordinal))
        {
            return "a different instance of the source answered than the one the request was sent to.";
        }

        if (provider.HistoryDoubtedAtUtc is not null)
        {
            return "the source's history is marked as possibly restored; confirm it was reconciled on the source's page.";
        }

        return null;
    }

    /// <summary>An administrator asks for the pending withdrawal to be tried again now.</summary>
    public async Task<ProviderWithdrawalRetryOutcome> RetryNowAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await jobs.FindAsync(jobId, cancellationToken);
        if (job is null)
        {
            return ProviderWithdrawalRetryOutcome.NotFound;
        }

        using var reservation = await ProviderJobCommandLock.AcquireAsync(job.Id, cancellationToken);
        await jobs.ReloadAsync(job, cancellationToken);
        if (!job.RetryWithdrawalNow(clock.UtcNow))
        {
            return ProviderWithdrawalRetryOutcome.NotPending;
        }

        await jobs.SaveChangesAsync(cancellationToken);
        return ProviderWithdrawalRetryOutcome.Scheduled;
    }

    /// <summary>
    /// An administrator's retry for a format: every pending withdrawal of that format of that request is made due at once.
    /// Returns how many were scheduled; none means nothing is pending (it may already have been confirmed).
    /// </summary>
    public async Task<int> RetryForFormatAsync(Guid requestId, Guid requestFormatId, CancellationToken cancellationToken)
    {
        var scheduled = 0;
        foreach (var job in (await jobs.ListActiveForFormatAsync(requestFormatId, cancellationToken))
                     .Where(job => job.RequestId == requestId && job.IsWithdrawalPending))
        {
            if (await RetryNowAsync(job.Id, cancellationToken) == ProviderWithdrawalRetryOutcome.Scheduled)
            {
                scheduled++;
            }
        }

        return scheduled;
    }

    private async Task SettleCancelledAsync(
        ProviderAcquisitionJob job, string evidence, bool release, CancellationToken cancellationToken)
    {
        job.SettleWithdrawalCancelled(evidence, clock.UtcNow);
        await FinishAsync(job, cancellationToken);
        if (release)
        {
            await ReleaseAtProviderAsync(job, cancellationToken);
        }
    }

    private async Task SettleNotRecalledAsync(ProviderAcquisitionJob job, string evidence, CancellationToken cancellationToken)
    {
        job.SettleWithdrawalNotRecalled(evidence, clock.UtcNow);
        await FinishAsync(job, cancellationToken);
    }

    private async Task RetryLaterAsync(
        ProviderAcquisitionJob job, string evidence, TimeSpan delay, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        job.RecordWithdrawalAttempt(evidence, now + delay, now);
        await jobs.SaveChangesAsync(cancellationToken);
    }

    private async Task FinishAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        await jobs.SaveChangesAsync(cancellationToken);
        if (claims is not null && job.LifecycleState == ProviderAcquisitionJobLifecycleState.Cancelled)
        {
            await claims.ReleaseForJobAsync(job.Id, cancellationToken);
        }

        await audit.WriteAsync(
            AuditActions.ProviderJobWithdrawalSettled, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
            new
            {
                job.Id, job.RequestId, job.RequestFormatId, job.ProviderId,
                Outcome = job.WithdrawalState.ToString(), job.WithdrawalAttempts, job.WithdrawalEvidence
            },
            cancellationToken);
    }

    private async Task AuditRecordedAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken) =>
        await audit.WriteAsync(
            AuditActions.ProviderJobWithdrawalRecorded, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
            new { job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, Reason = job.WithdrawalReason?.ToString() },
            cancellationToken);

    /// <summary>Best effort, as ever: the job is ended here either way, and the provider's own retention cleans up.</summary>
    private async Task ReleaseAtProviderAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken)
    {
        if (job.ProviderJobId is not { } providerJobId ||
            await providers.FindAsync(job.ExternalProviderId, cancellationToken) is not { } provider)
        {
            return;
        }

        try
        {
            var apiKey = provider.HasApiKey
                ? protector.Unprotect(ExternalProviderSecretPurposes.ApiKey, provider.ProtectedApiKey!, provider.ApiKeyFormatVersion)
                : null;
            await client.TryDeleteAcquireAsync(provider.BaseUrl, apiKey, providerJobId, cancellationToken);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            // Nothing more can be learned from a provider that cannot be reached; the job is already settled.
        }
    }

    private static bool IsInconclusive(ExternalProviderJobStatus status, ProviderAuthorizationState? authorization) =>
        status.State switch
        {
            ProviderAcquisitionJobLifecycleState.Completed => false,
            ProviderAcquisitionJobLifecycleState.Cancelled or ProviderAcquisitionJobLifecycleState.Failed =>
                authorization is not (ProviderAuthorizationState.Uncertain or ProviderAuthorizationState.Submitted
                    or ProviderAuthorizationState.Ended),
            _ => authorization is null or ProviderAuthorizationState.None
        };

    private static bool IsTransportFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or TimeoutException or ExternalProviderProtocolException
            or System.Text.Json.JsonException ||
        exception is TaskCanceledException && !cancellationToken.IsCancellationRequested;

    private static TimeSpan BackOff(int attempt)
    {
        var seconds = FirstRetryDelay.TotalSeconds * Math.Pow(2, Math.Min(attempt - 1, 10));
        return TimeSpan.FromSeconds(Math.Min(seconds, LongestRetryDelay.TotalSeconds));
    }

    private static TimeSpan Clamp(int? providerHintSeconds, int defaultSeconds, int minimumSeconds, int maximumSeconds) =>
        TimeSpan.FromSeconds(Math.Clamp(providerHintSeconds ?? defaultSeconds, minimumSeconds, maximumSeconds));

    /// <summary>
    /// Facts only: the state and authorization the provider reported. Provider prose is never copied in, so the stored
    /// evidence is bounded and safe to show an administrator.
    /// </summary>
    private static string Describe(ExternalProviderJobStatus status, ProviderAuthorizationState? authorization) =>
        $"The source reported the job as {status.State.ToString().ToLowerInvariant()}" +
        (authorization is { } state ? $", authorization {state.ToString().ToLowerInvariant()}." : ", with no authorization reported.");
}
