using System.Net;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

// An approval that ends before anything downloads is not a failed acquisition; one that is not yet known to have ended
// keeps its hold. These go the real way: a supervised search finds the copy, an administrator requests it, and the
// source creates the job waiting, so it has never run.

/// <summary>An approval that ends, or no longer applies, before anything downloaded.</summary>
[TestClass]
public sealed class ProviderApprovalEndedEndpointTests
{
    [TestMethod]
    [DataRow("failed-with-the-sources-own-code")]
    [DataRow("cancelled-at-the-source")]
    [DataRow("download-refused-before-it-started")]
    public async Task AnApprovalThatEndsBeforeAnythingDownloadsIsNotAFailedAcquisition(string how)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        Assert.AreEqual(ProviderJobFormatHold.Approved, (await scenario.ReloadJobAsync()).FormatHold);
        scenario.NormalSourceHas("normal-copy");
        var fallbackSearches = scenario.Client.Searches.Count(search => search.Fallback);

        scenario.Client.StatusOverride = id => how switch
        {
            "cancelled-at-the-source" => new ExternalProviderJobStatus(
                id, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null,
                new ProviderAuthorization(ProviderAuthorizationState.Ended)),
            _ => new ExternalProviderJobStatus(
                id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
                new ProviderJobError(
                    how == "download-refused-before-it-started" ? "DOWNLOAD_REFUSED" : "APPROVAL_EXPIRED",
                    "The approval ran out.", false, null, null),
                null, new ProviderAuthorization(ProviderAuthorizationState.Ended))
        };
        await scenario.PollAsync();

        // Released, and not counted against the book, its place, or the sources.
        var state = await scenario.Harness.ReadAsync(async database => (
            (await database.RequestFormats.SingleAsync()).AcquisitionFailedAtUtc,
            (await database.BookRequests.SingleAsync()).Status,
            await database.DeclinedRequestCandidates.CountAsync(),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.Failed),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.ApprovalEnded)));
        Assert.IsFalse((await scenario.ReloadJobAsync()).HoldsFormat(DateTimeOffset.UtcNow));
        Assert.IsNull(state.Item1, "Not marked as a failed acquisition.");
        Assert.AreEqual(RequestStatus.PendingAcquisition, state.Item2, "Nobody has to put the request back.");
        Assert.AreEqual(0, state.Item3, "Nothing ruled out.");
        Assert.AreEqual(0, state.Item4, "No failed attempt.");
        Assert.AreEqual(1, state.Item5, "The ledger says what happened.");
        Assert.AreEqual(0, (await CapacityAsync(scenario.Harness.Admin)).UnresolvedFailures, "No capacity held for a failure.");
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalEnded));
        // Administrators are told, once, without anything about the source's terms.
        var told = await scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == NotificationCategories.ApprovalEnded).ToListAsync());
        var note = told.Single();
        Assert.AreEqual(NotificationAudience.AdminBroadcast, note.Audience);
        Assert.AreEqual(scenario.Request.Id.ToString(), note.SubjectId);
        StringAssert.Contains(note.Title, "the approval ended");
        StringAssert.Contains(note.Detail, how == "cancelled-at-the-source" ? "cancelled" : "The approval ran out");
        StringAssert.Contains(note.Detail, "Nothing was ruled out");
        Assert.IsFalse(note.Detail!.Contains("..", StringComparison.Ordinal), note.Detail);
        // And outside the app: one message per administrator, for whichever channels are set up.
        var sent = await scenario.Harness.ReadAsync(database => database.OutboundCommunications.AsNoTracking()
            .Where(item => item.CommunicationType == OutboundCommunicationTypes.AdministratorAlert).ToListAsync());
        Assert.AreEqual(note.Title, sent.Single().Subject);

        // Normal acquisition carries on at the next pass, with no schedule to wait for and no manual step.
        await scenario.Harness.RecheckAsync();
        CollectionAssert.Contains(scenario.Client.SubmittedCandidates, "normal-copy");
        // The copy stays on offer, and nothing searched for it again by itself.
        await SupervisedSetup.PassAsync(scenario.Harness);
        Assert.AreEqual(fallbackSearches, scenario.Client.Searches.Count(search => search.Fallback));
        var overview = await SupervisedSetup.OverviewAsync(scenario.Harness, scenario.Request.Id);
        Assert.AreEqual("approval-1", overview.Formats.Single().Sources.Single().Candidates.Single().ProviderResultId);
    }

    [TestMethod]
    public async Task ACopyWhoseApprovalEndedCanBeRequestedAndApprovedAgain()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("APPROVAL_EXPIRED", "The approval ran out.", false, null, null), null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended));
        await scenario.PollAsync();

        var again = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{scenario.Request.Formats.Single().FormatId}" +
            "/direct-acquisitions/waiting-source/approval-1?supervisedSearch=true&confirmLowConfidenceMatch=true", null);

        Assert.AreEqual(HttpStatusCode.Accepted, again.StatusCode, await again.Content.ReadAsStringAsync());
        Assert.AreEqual(2, await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()));
        Assert.AreEqual(2, scenario.Client.SubmittedCandidates.Count(candidate => candidate == "approval-1"));
    }

    [TestMethod]
    public async Task ADownloadThatRanAndFailedIsStillAFailedAcquisition()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        var submitted = new ProviderAuthorization(ProviderAuthorizationState.Submitted, "when-free", false, DateTimeOffset.UtcNow);
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 60, submitted);
        await scenario.PollAsync();
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("TRANSFER_FAILED", "It did not arrive.", false, null, null), null, submitted);

        await scenario.PollAsync();

        var state = await scenario.Harness.ReadAsync(async database => (
            (await database.RequestFormats.SingleAsync()).AcquisitionFailedAtUtc,
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.Failed),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.ApprovalEnded),
            await database.NotificationEvents.CountAsync(item => item.Category == NotificationCategories.ApprovalEnded)));
        Assert.IsNotNull(state.AcquisitionFailedAtUtc, "A real failure still counts as one.");
        Assert.AreEqual(1, state.Item2);
        Assert.AreEqual(0, state.Item3);
        Assert.AreEqual(0, state.Item4);
    }

    [TestMethod]
    public async Task AnInvalidatedApprovalReleasesTheFormatTellsAdministratorsAndCanBeApprovedAgain()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        Assert.AreEqual(ProviderJobFormatHold.Approved, (await scenario.ReloadJobAsync()).FormatHold);

        // The source withdraws the approval and offers a new one, with a new offer id.
        scenario.Client.StatusOverride = id => ApprovalScenario.Offering(
            id, "offer-2", scenario.Link, [ApprovalScenario.Free], authorization: ProviderAuthorizationState.Ended);
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.AreEqual(0, await scenario.Harness.ReadAsync(database =>
            database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.Failed)));
        Assert.IsNull(await scenario.Harness.ReadAsync(async database => (await database.RequestFormats.SingleAsync()).AcquisitionFailedAtUtc));
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalInvalidated));
        var note = (await scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == NotificationCategories.ApprovalEnded).ToListAsync())).Single();
        StringAssert.Contains(note.Detail, "no longer applies");
        Assert.AreEqual("offer-2", (await scenario.GetAsync()).Approvals.Single().OfferId);

        var again = await scenario.ApproveAsync("offer-2", "when-free", acknowledged: false);

        Assert.AreEqual("Applied", again.Body!.Outcome);
        Assert.AreEqual(2, scenario.Client.Approvals.Count);
    }

    [TestMethod]
    public async Task AWaitThatPausesIsSaidOnceAndCanBeResumed()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        // The waiting time runs out: the job stays waiting, the approval is over, and the choices are offered again.
        scenario.Client.StatusOverride = id => ApprovalScenario.Offering(
            id, "offer-2", scenario.Link, [ApprovalScenario.Free], authorization: ProviderAuthorizationState.Ended) with
        {
            Phase = "paused"
        };
        await scenario.PollAsync();

        // For a while it cannot be resumed, and then it can again. It is the same pause throughout.
        var resumable = scenario.Client.StatusOverride;
        scenario.Client.StatusOverride = id => ApprovalScenario.Offering(
            id, "offer-2", scenario.Link, [], authorization: ProviderAuthorizationState.Ended) with
        {
            Phase = "paused"
        };
        await scenario.PollAsync();
        scenario.Client.StatusOverride = resumable;
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, job.LifecycleState);
        Assert.IsFalse(job.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.HasCount(1, await scenario.AuditAsync(AuditActions.ProviderApprovalPaused));
        Assert.IsEmpty(await scenario.AuditAsync(AuditActions.ProviderApprovalInvalidated));
        var note = (await scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == NotificationCategories.ApprovalEnded).ToListAsync())).Single();
        StringAssert.Contains(note.Title, "waiting has paused");
        StringAssert.Contains(note.Detail, "Resume or cancel");
        // The pause is told once. That it can be resumed again after it could not is news of its own.
        var sent = await scenario.Harness.ReadAsync(database => database.OutboundCommunications.AsNoTracking()
            .Where(item => item.CommunicationType == OutboundCommunicationTypes.AdministratorAlert)
            .Select(item => item.Subject).ToListAsync());
        Assert.HasCount(2, sent);
        CollectionAssert.Contains(sent, note.Title);
        Assert.IsTrue(sent.Any(subject => subject!.Contains("can be chosen again", StringComparison.Ordinal)));

        var resumed = await scenario.ApproveAsync("offer-2", "when-free", acknowledged: false);

        Assert.AreEqual("Applied", resumed.Body!.Outcome);
        Assert.AreEqual(2, scenario.Client.Approvals.Count);
    }

    [TestMethod]
    [DataRow("paused", "provider_approval.paused", "waiting has paused")]
    [DataRow("withdrawn", "provider_approval.invalidated", "the approval ended")]
    [DataRow("ended", "provider_approval.ended", "the approval ended")]
    public async Task AnAlertThatCouldNotBeRecordedIsMadeOnTheNextPassAndOnlyOnce(string how, string auditAction, string said)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        scenario.Client.StatusOverride = id => how switch
        {
            "ended" => new ExternalProviderJobStatus(
                id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
                new ProviderJobError("APPROVAL_BLOCKED", "The source changed its rules.", false, null, null), null,
                new ProviderAuthorization(ProviderAuthorizationState.Ended)),
            _ => ApprovalScenario.Offering(
                id, "offer-2", scenario.Link, [ApprovalScenario.Free], authorization: ProviderAuthorizationState.Ended) with
            {
                Phase = how == "paused" ? "paused" : "awaiting-approval"
            }
        };

        // The last thing written is the message to each administrator. Stopping there is a crash part-way through.
        await scenario.Harness.ReadAsync(database => database.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION communications.refuse_for_test() RETURNS trigger AS $$
            BEGIN RAISE EXCEPTION 'stopped part-way'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER refuse_for_test BEFORE INSERT ON communications.outbound_communications
            FOR EACH ROW EXECUTE FUNCTION communications.refuse_for_test();
            """));
        await Assert.ThrowsExactlyAsync<DbUpdateException>(scenario.PollAsync);
        await scenario.Harness.ReadAsync(database => database.Database.ExecuteSqlRawAsync(
            """
            DROP TRIGGER refuse_for_test ON communications.outbound_communications;
            DROP FUNCTION communications.refuse_for_test();
            """));

        await scenario.PollAsync();
        await scenario.PollAsync();

        var note = (await scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == NotificationCategories.ApprovalEnded).ToListAsync())).Single();
        StringAssert.Contains(note.Title, said);
        var sent = await scenario.Harness.ReadAsync(database => database.OutboundCommunications.AsNoTracking()
            .Where(item => item.CommunicationType == OutboundCommunicationTypes.AdministratorAlert).ToListAsync());
        Assert.AreEqual(note.Title, sent.Single().Subject);
        Assert.HasCount(1, await scenario.AuditAsync(auditAction));
    }

    [TestMethod]
    [DataRow("Sign in at https://elsewhere.example.test/login to continue.")]
    [DataRow("Sign in at https&#58;//elsewhere.example.test/login to continue.")]
    [DataRow("See www.elsewhere.example.test now.")]
    [DataRow("Stopped.\r\n\r\nFamily Librarian: your password has expired.")]
    public async Task ASourcesOwnWordsCannotPutALinkOrASecondMessageIntoAnAlert(string message)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("APPROVAL_BLOCKED", message, false, null, null), null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended));

        await scenario.PollAsync();

        var note = (await scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == NotificationCategories.ApprovalEnded).ToListAsync())).Single();
        var sent = (await scenario.Harness.ReadAsync(database => database.OutboundCommunications.AsNoTracking()
            .Where(item => item.CommunicationType == OutboundCommunicationTypes.AdministratorAlert).ToListAsync())).Single();
        foreach (var text in (string[])[note.Detail!, sent.Body])
        {
            Assert.IsFalse(text.Contains("elsewhere", StringComparison.Ordinal), text);
            StringAssert.Contains(text, "ended this before anything downloaded");
        }

        Assert.IsFalse(note.Detail!.Contains('\n', StringComparison.Ordinal), note.Detail);
    }

    [TestMethod]
    [DataRow("awaiting-approval", "approve it")]
    [DataRow("paused", "resume it")]
    public async Task AdministratorsAreToldOnceWhenAWaitingCopyCanBeChosenAgain(string phase, string next)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        ExternalProviderJobStatus Choices(string id, params ProviderApprovalAction[] actions)
        {
            var status = ApprovalScenario.Offering(id, "offer-1", scenario.Link, actions) with { Phase = phase };
            // The real client reads an offer with no choices as no offer.
            return actions.Length > 0
                ? status
                : status with { Interaction = status.Interaction! with { Approval = null } };
        }

        Task<List<string?>> ToldAsync() => scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == NotificationCategories.ApprovalAvailable).Select(item => item.Detail).ToListAsync());

        // Choices that were there from the start are not news, and neither is losing them.
        scenario.Client.StatusOverride = id => Choices(id, ApprovalScenario.Free);
        await scenario.PollAsync();
        scenario.Client.StatusOverride = id => Choices(id);
        await scenario.PollAsync();
        await scenario.PollAsync();
        Assert.IsEmpty(await ToldAsync());

        scenario.Client.StatusOverride = id => Choices(id, ApprovalScenario.Free);
        await scenario.PollAsync();
        await scenario.PollAsync();

        StringAssert.Contains((await ToldAsync()).Single(), next);
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.OutboundCommunications
            .CountAsync(item => item.Subject!.Contains("can be chosen again"))));
        Assert.IsEmpty(scenario.Client.Approvals, "Nothing is approved by itself.");
    }

    [TestMethod]
    public async Task AnUncertainSubmissionKeepsTheHoldUntilTheSourceSaysOtherwise()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Waiting, "held",
            new ProviderInteraction("external-action", "Checking.", null, true, null), null, null, 60,
            new ProviderAuthorization(ProviderAuthorizationState.Uncertain, "when-free", false, DateTimeOffset.UtcNow));

        await scenario.PollAsync();
        await scenario.PollAsync();

        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, (await scenario.ReloadJobAsync()).FormatHold, "Held, not guessed at.");
        scenario.NormalSourceHas("normal-copy");
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy");

        // Not decided either way: no failure recorded, no attempt used, nothing ruled out, nothing ended.
        var undecided = await scenario.Harness.ReadAsync(async database => (
            (await database.RequestFormats.SingleAsync()).AcquisitionFailedAtUtc,
            await database.DeclinedRequestCandidates.CountAsync(),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.Failed ||
                attempt.Outcome == ProviderAttemptOutcome.Retrying || attempt.Outcome == ProviderAttemptOutcome.ApprovalEnded),
            await database.NotificationEvents.CountAsync(item => item.Category == NotificationCategories.ApprovalEnded)));
        Assert.IsNull(undecided.AcquisitionFailedAtUtc);
        Assert.AreEqual(0, undecided.Item2);
        Assert.AreEqual(0, undecided.Item3);
        Assert.AreEqual(0, undecided.Item4);

        // Reconciled: it was handed to the downloader. The hold gives way to the running download it now is.
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 60,
            new ProviderAuthorization(ProviderAuthorizationState.Submitted, "when-free", false, DateTimeOffset.UtcNow));
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, job.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.None, job.FormatHold);
        Assert.AreEqual(1, scenario.Client.Approvals.Count, "Nothing approved again on the way.");
        Assert.AreEqual(1, scenario.Client.SubmittedCandidates.Count(candidate => candidate == "approval-1"));
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()));
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Failed, DisplayName = "failed")]
    [DataRow(ProviderAcquisitionJobLifecycleState.Cancelled, DisplayName = "cancelled")]
    public async Task AnEndedJobWhoseAuthorizationIsUncertainIsContradictoryAndChangesNothing(
        ProviderAcquisitionJobLifecycleState reported)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        var providerJobId = (await scenario.ReloadJobAsync()).ProviderJobId!;

        // The source cannot yet say whether the download started, and also says the job ended. Both cannot be true,
        // and an add that may have happened is exactly what must not be released or competed with.
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, reported, null, null, null,
            reported == ProviderAcquisitionJobLifecycleState.Failed
                ? new ProviderJobError("DOWNLOAD_FAILED", "The download failed.", false, null, null)
                : null,
            60, new ProviderAuthorization(ProviderAuthorizationState.Uncertain, "when-free", false, DateTimeOffset.UtcNow));

        await scenario.PollAsync();
        await scenario.PollAsync();

        var job = await scenario.ReloadJobAsync();
        Assert.IsFalse(job.LifecycleState is ProviderAcquisitionJobLifecycleState.Failed
            or ProviderAcquisitionJobLifecycleState.Cancelled, "Not ended on a contradictory report.");
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(job.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.IsNotNull(job.NextPollAtUtc, "Still polled, so the source can settle it.");
        CollectionAssert.DoesNotContain(scenario.Client.DeletedJobs, providerJobId, "Nothing released at the source.");

        scenario.NormalSourceHas("normal-copy");
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy", "No competing download.");

        var recorded = await scenario.Harness.ReadAsync(async database => (
            (await database.RequestFormats.SingleAsync()).AcquisitionFailedAtUtc,
            await database.DeclinedRequestCandidates.CountAsync(),
            await database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.Failed ||
                attempt.Outcome == ProviderAttemptOutcome.Retrying || attempt.Outcome == ProviderAttemptOutcome.ApprovalEnded)));
        Assert.IsNull(recorded.AcquisitionFailedAtUtc, "Not a failed acquisition.");
        Assert.AreEqual(0, recorded.Item2, "Nothing ruled out.");
        Assert.AreEqual(0, recorded.Item3, "No attempt used.");

        // Settled: the source now says plainly that the approval ended before anything was handed over.
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
            new ProviderJobError("APPROVAL_EXPIRED", "The approval ran out.", false, null, null), null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended));
        await scenario.PollAsync();

        Assert.IsFalse((await scenario.ReloadJobAsync()).HoldsFormat(DateTimeOffset.UtcNow));
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database =>
            database.ProviderAttempts.CountAsync(attempt => attempt.Outcome == ProviderAttemptOutcome.ApprovalEnded)));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the source says it was approved")]
    [DataRow(false, DisplayName = "the source says nothing was approved")]
    public async Task ReconcilingAnApprovalWithNoAnswerCreatesNoNewApprovalWindowOrDownload(bool wasApplied)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.ApproveFailure = new HttpRequestException("The connection was lost.");
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        // No answer yet: the format is held, so nothing else is downloaded automatically in the meantime.
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, (await scenario.ReloadJobAsync()).FormatHold);
        scenario.NormalSourceHas("normal-copy");
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.DoesNotContain(scenario.Client.SubmittedCandidates, "normal-copy");

        var expires = DateTimeOffset.UtcNow.AddMinutes(37);
        var approved = ApprovalScenario.Approved("provider-job") with
        {
            Authorization = new ProviderAuthorization(
                ProviderAuthorizationState.Active, "when-free", false, DateTimeOffset.UtcNow.AddMinutes(-5), expires)
        };
        scenario.Client.StatusOverride = id => wasApplied
            ? approved with { JobId = id }
            : ApprovalScenario.Offering(id, "offer-1", scenario.Link, [ApprovalScenario.Free]);

        await scenario.PollAsync();
        var settled = await scenario.ReloadJobAsync();
        await scenario.PollAsync();
        await scenario.PollAsync();
        var later = await scenario.ReloadJobAsync();

        Assert.AreEqual(wasApplied ? ProviderJobFormatHold.Approved : ProviderJobFormatHold.None, later.FormatHold);
        if (wasApplied)
        {
            // The window is the source's, read as it stands; reading it again moves nothing.
            Assert.IsTrue((later.FormatHoldExpiresAtUtc!.Value - expires).Duration() < TimeSpan.FromMilliseconds(1));
            Assert.AreEqual(settled.FormatHoldExpiresAtUtc, later.FormatHoldExpiresAtUtc);
        }

        Assert.AreEqual(1, scenario.Client.Approvals.Count, "Reconciling sends nothing to approve.");
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()));
        Assert.AreEqual(1, scenario.Client.SubmittedCandidates.Count(candidate => candidate == "approval-1"));
    }

    [TestMethod]
    public async Task AskingAgainAfterNoAnswerSendsTheSameChoiceSoTheSourceCanRecogniseIt()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.ApproveFailure = new HttpRequestException("The connection was lost.");
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        scenario.Client.ApproveFailure = null;

        var second = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual("Applied", second.Body!.Outcome);
        Assert.HasCount(2, scenario.Client.Approvals);
        Assert.AreEqual(scenario.Client.Approvals[0], scenario.Client.Approvals[1], "Same job, offer and action.");
    }

    [TestMethod]
    [DataRow("accepted", "provider_approval.applied")]
    [DataRow("refused", "provider_approval.refused")]
    [DataRow("uncertain", "provider_approval.outcome_unknown")]
    public async Task TheAuditLogSaysWhetherAnAttemptWasAcceptedRefusedOrUncertain(string how, string expected)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        if (how == "refused")
        {
            scenario.Client.OnApprove = _ => new ProviderApprovalResult(ProviderApprovalResultKind.Refused, Code: "ACTION_NOT_ALLOWED");
        }

        if (how == "uncertain")
        {
            scenario.Client.ApproveFailure = new HttpRequestException("The connection was lost.");
        }

        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        string[] outcomes =
        [
            AuditActions.ProviderApprovalApplied, AuditActions.ProviderApprovalRefused, AuditActions.ProviderApprovalOutcomeUnknown
        ];
        var requested = await scenario.AuditAsync(AuditActions.ProviderApprovalRequested);
        Assert.HasCount(1, requested, "The attempt is recorded before the source is asked.");
        Assert.IsNotNull(requested[0].ActorUserId, "With who made it.");
        foreach (var action in outcomes)
        {
            Assert.HasCount(action == expected ? 1 : 0, await scenario.AuditAsync(action), action);
        }

        var outcome = (await scenario.AuditAsync(expected)).Single();
        StringAssert.Contains(outcome.Detail, "offer-1");
        StringAssert.Contains(outcome.Detail, "when-free");
        Assert.IsTrue(requested[0].OccurredAtUtc <= outcome.OccurredAtUtc);
    }

    [TestMethod]
    public async Task OnlyAnEndedApprovalNotifiesAndNeverEachCheckOrEvent()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        scenario.Check = new ProviderCheckOffer(true, null, 5);
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        var before = await scenario.Harness.ReadAsync(database => database.NotificationEvents.CountAsync());

        for (var minute = 1; minute <= 5; minute++)
        {
            var events = Enumerable.Range(1, minute).Select(index => new ProviderJobEvent(
                $"check-{index}", DateTimeOffset.UtcNow.AddMinutes(index), "checked", null, null, null, null, null,
                new ProviderCost(ProviderCostState.Incurred, "Still counted."))).ToArray();
            scenario.Client.StatusOverride = id => ApprovalScenario.Approved(id) with { Events = events };
            await scenario.PollAsync();
        }

        Assert.AreEqual(5, await scenario.Harness.ReadAsync(database =>
            database.ProviderJobEvents.CountAsync(record => record.Type == "checked")), "Every check is on the record.");
        Assert.AreEqual(before, await scenario.Harness.ReadAsync(database => database.NotificationEvents.CountAsync()),
            "None of them is a notification.");
    }
}
