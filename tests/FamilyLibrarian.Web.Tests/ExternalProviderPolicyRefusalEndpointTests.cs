using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Operations;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

// A provider that refuses one copy by its own policy when POST /acquire arrives (protocol v2 §8's synchronous 403
// POLICY_BLOCKED) has created no job and read no bytes. Family Librarian must settle the intent it saved, say why in
// the administrator's own words, and neither record a download failure nor repeat the refused submission. A lost
// response is a different outcome and still settles through an idempotent replay.

/// <summary>A policy refusal the provider gives at submission time rather than at search time.</summary>
[TestClass]
public sealed class ExternalProviderPolicyRefusalEndpointTests
{
    [TestMethod]
    public async Task ARefusalOnTheFirstSubmissionSettlesTheIntentAndIsNotAFailure()
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Offers("blocked-copy");
        scenario.RefusesEverySubmission();

        await scenario.Harness.RecheckAsync();

        var job = await scenario.JobAsync();
        Assert.IsNull(job.ProviderJobId, "The provider created no job.");
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual("POLICY_BLOCKED", job.ErrorCode);
        Assert.IsNull(job.NextPollAtUtc, "A settled intent is never polled or resubmitted.");
        await scenario.AssertNothingWasFailedOrRuledOutAsync();
        await scenario.AssertTheAdministratorSeesTheRefusalAsync();

        // A later poll has nothing to do: the same refused submission is never repeated.
        var submissions = scenario.Harness.Client.SubmittedCandidates.Count;
        await scenario.Harness.PollAsync();
        Assert.AreEqual(submissions, scenario.Harness.Client.SubmittedCandidates.Count);
    }

    [TestMethod]
    public async Task ARefusalOnARecoveredIntentSettlesItAndTheNextPollDoesNothing()
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Offers("blocked-copy");
        // The first answer is lost, so the saved intent stays unsubmitted for the poller to replay.
        scenario.Harness.Client.SubmitFailure = new HttpRequestException("The response was lost.");
        await scenario.Harness.RecheckAsync();
        var lost = await scenario.JobAsync();
        Assert.IsNull(lost.ProviderJobId);
        Assert.IsNotNull(lost.NextPollAtUtc, "A lost response is replayed, not settled.");

        // The provider's policy changes before Family Librarian replays it.
        scenario.Harness.Client.SubmitFailure = null;
        scenario.RefusesEverySubmission();
        await scenario.MakeJobsDueAsync();
        await scenario.Harness.PollAsync();

        var settled = await scenario.JobAsync();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, settled.LifecycleState);
        Assert.AreEqual("POLICY_BLOCKED", settled.ErrorCode);
        Assert.IsNull(settled.NextPollAtUtc);
        Assert.AreEqual(2, scenario.Harness.Client.SubmittedKeys.Count, "The original submission and its replay.");
        Assert.AreEqual(1, scenario.Harness.Client.SubmittedKeys.Distinct().Count(), "The replay reused the saved key.");
        await scenario.AssertNothingWasFailedOrRuledOutAsync();
        await scenario.AssertTheAdministratorSeesTheRefusalAsync();

        var submissions = scenario.Harness.Client.SubmittedCandidates.Count;
        await scenario.Harness.PollAsync();
        Assert.AreEqual(submissions, scenario.Harness.Client.SubmittedCandidates.Count, "Nothing is submitted again.");
    }

    [TestMethod]
    public async Task ALostResponseReplaysTheSameKeyAndTheAcceptedJobSurvivesALaterPolicyChange()
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Offers("accepted-copy");
        scenario.Harness.Client.SubmitFailure = new TimeoutException("The response was lost.");
        await scenario.Harness.RecheckAsync();
        Assert.IsNull((await scenario.JobAsync()).ProviderJobId);

        // The replay reaches the job the provider already accepted, with the same key.
        scenario.Harness.Client.SubmitFailure = null;
        await scenario.MakeJobsDueAsync();
        await scenario.Harness.PollAsync();
        var accepted = await scenario.JobAsync();
        Assert.IsNotNull(accepted.ProviderJobId, "The original job was recovered.");
        Assert.AreEqual("waiting-job-1", accepted.ProviderJobId);
        Assert.AreEqual(2, scenario.Harness.Client.SubmittedKeys.Count);
        Assert.AreEqual(1, scenario.Harness.Client.SubmittedKeys.Distinct().Count());
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()),
            "No duplicate job was created.");

        // The policy would refuse a new submission now, but this job already exists: it is polled, not resubmitted.
        scenario.RefusesEverySubmission();
        await scenario.Harness.PollAsync();
        var completed = await scenario.JobAsync();
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()));
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, completed.LifecycleState);
        Assert.AreEqual(2, scenario.Harness.Client.SubmittedCandidates.Count,
            "An accepted job is never submitted again, whatever the policy now says.");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TheWithdrawalOptInIsSavedWithTheIntentAndRepeatedOnEveryReplayOnlyWhenNegotiated(bool sourceAnnouncesIt)
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Offers("accepted-copy");
        await scenario.Harness.ReadAsync(async database =>
        {
            var provider = await database.ExternalProviders.SingleAsync();
            provider.RecordTestResult(
                true, null, "2", sourceAnnouncesIt ? "features:acquire-withdrawal" : "features:other", null, DateTimeOffset.UtcNow,
                instanceId: "instance-a", manifestReached: true);
            await database.SaveChangesAsync();
            return 0;
        });
        scenario.Harness.Client.SubmitFailure = new TimeoutException("The response was lost.");

        await scenario.Harness.RecheckAsync();

        // The decision is saved with the intent, before any answer, so a restart or a lost response cannot lose it.
        var saved = await scenario.JobAsync();
        Assert.IsNull(saved.ProviderJobId);
        Assert.AreEqual(sourceAnnouncesIt, saved.AcquireWithdrawalOptIn);
        Assert.AreEqual("instance-a", saved.ProviderInstanceId);
        Assert.AreEqual(sourceAnnouncesIt, scenario.Harness.Client.SubmittedWithWithdrawalOptIn[saved.IdempotencyKey]);

        // The normal replay repeats exactly what the original announced.
        scenario.Harness.Client.SubmitFailure = null;
        await scenario.MakeJobsDueAsync();
        await scenario.Harness.PollAsync();
        Assert.AreEqual(2, scenario.Harness.Client.SubmittedKeys.Count);
        Assert.AreEqual(sourceAnnouncesIt, scenario.Harness.Client.SubmittedWithWithdrawalOptIn[saved.IdempotencyKey]);
        Assert.AreEqual(sourceAnnouncesIt, (await scenario.JobAsync()).AcquireWithdrawalOptIn);
    }

    [TestMethod]
    public async Task AnAdministratorRequestingARefusedCopyIsToldWhyAndNothingIsFailed()
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Offers("blocked-copy");
        scenario.RefusesEverySubmission();

        using var response = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{scenario.FormatId}/direct-acquisitions/" +
            "waiting-source/blocked-copy?confirmLowConfidenceMatch=true", null);

        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "Excluded by this source's policy");
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, (await scenario.JobAsync()).LifecycleState);
        await scenario.AssertNothingWasFailedOrRuledOutAsync();
    }

    [TestMethod]
    public async Task ARefusalBeforeAnythingWasSentLeavesNoFailedAttemptForTheSource()
    {
        await using var scenario = await PolicyRefusalScenario.CreateAsync();
        scenario.Offers("blocked-copy");
        scenario.RefusesEverySubmission();

        await scenario.Harness.RecheckAsync();

        var sources = await scenario.Harness.Admin.GetFromJsonAsync<AdminSourcesResponse>("/api/v1/admin/tasks/sources");
        Assert.IsNotNull(sources);
        var source = sources.Sources.Single(entry => entry.ProviderId == "waiting-source");
        Assert.AreEqual("CandidatesFound", source.LastOutcome, "A refusal is not a source problem.");
        var tasks = await scenario.Harness.Admin.GetFromJsonAsync<AdminTasksResponse>("/api/v1/admin/tasks/");
        Assert.IsNotNull(tasks);
        // The built-in catalogue, never downloaded in a test database, is the only other source that could be listed.
        Assert.IsEmpty(tasks.SourceIssues!.Where(issue => issue.Name != "Project Gutenberg catalogue"),
            "Nothing about the source needs attention.");
    }
}

/// <summary>One request, and a simulated source whose policy can refuse the submission.</summary>
internal sealed class PolicyRefusalScenario : IAsyncDisposable
{
    private readonly WebTestFixture _fixture;

    private PolicyRefusalScenario(WebTestFixture fixture, WaitingHarness harness, BookRequestResponse request)
    {
        _fixture = fixture;
        Harness = harness;
        Request = request;
    }

    public WaitingHarness Harness { get; }

    public BookRequestResponse Request { get; }

    public Guid FormatId => Request.Formats.Single().FormatId;

    public static async Task<PolicyRefusalScenario> CreateAsync()
    {
        var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var harness = await WaitingHarness.CreateAsync(fixture);
        return new(fixture, harness, await harness.RequestHobbitAsync());
    }

    /// <summary>An ordinary search finds exactly this copy.</summary>
    public void Offers(string reference) =>
        Harness.Client.Script = search => [WaitingRecheckClient.Identifier(reference, search)];

    /// <summary>The source's own policy refuses this exact copy, as a provider does before creating any job.</summary>
    public void RefusesEverySubmission() =>
        Harness.Client.SubmitOverride = (_, _) => ExternalProviderAcquireSubmission.PolicyBlocked(
            "Excluded by this source's policy: the title ends with a marker it never downloads.");

    public Task<ProviderAcquisitionJob> JobAsync() =>
        Harness.ReadAsync(database => database.ProviderAcquisitionJobs.AsNoTracking().SingleAsync());

    /// <summary>Everything a saved intent may have left behind, as if its usual wait had passed.</summary>
    public Task MakeJobsDueAsync() => Harness.ReadAsync(database => database.ProviderAcquisitionJobs
        .ExecuteUpdateAsync(set => set.SetProperty(job => job.NextPollAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1))));

    /// <summary>
    /// A policy refusal is not a failed acquisition: the format keeps its place, no copy is ruled out and no
    /// failed, blocked or throttled attempt is recorded against the source.
    /// </summary>
    public async Task AssertNothingWasFailedOrRuledOutAsync()
    {
        var state = await Harness.ReadAsync(async database => new
        {
            FailedAt = (await database.RequestFormats.SingleAsync(item => item.Id == FormatId)).AcquisitionFailedAtUtc,
            Status = (await database.BookRequests.SingleAsync(item => item.Id == Request.Id)).Status,
            RuledOut = await database.DeclinedRequestCandidates.CountAsync(),
            FailedAttempts = await database.ProviderAttempts.CountAsync(attempt =>
                attempt.Outcome == ProviderAttemptOutcome.Failed ||
                attempt.Outcome == ProviderAttemptOutcome.Blocked ||
                attempt.Outcome == ProviderAttemptOutcome.Paused),
            Active = await database.ProviderAcquisitionJobs.CountAsync(job => job.RequestFormatId == FormatId &&
                (job.LifecycleState == ProviderAcquisitionJobLifecycleState.Queued ||
                 job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running ||
                 job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting))
        });
        Assert.IsNull(state.FailedAt, "A policy refusal does not mark the format as failed.");
        Assert.AreEqual(RequestStatus.PendingAcquisition, state.Status, "Nobody has to put the request back.");
        Assert.AreEqual(0, state.RuledOut, "Nothing was ruled out.");
        Assert.AreEqual(0, state.FailedAttempts, "No failed, blocked or throttled attempt is recorded.");
        Assert.AreEqual(0, state.Active, "Nothing holds the format.");
        Assert.AreEqual(0, (await CapacityAsync(Harness.Admin)).UnresolvedFailures, "No capacity is held for a failure.");
    }

    /// <summary>The provider activity ledger carries the source's own, already-sanitized reason.</summary>
    public async Task AssertTheAdministratorSeesTheRefusalAsync()
    {
        var attempts = await Harness.AttemptsAsync(Request.Id);
        Assert.IsFalse(attempts.Any(attempt => attempt.Outcome == nameof(ProviderAttemptOutcome.Failed)));
        var refusal = attempts.Single(attempt => attempt.Outcome == nameof(ProviderAttemptOutcome.CandidatesFound));
        StringAssert.Contains(refusal.Summary, "Excluded by this source's policy");
        StringAssert.Contains(refusal.Summary.ToLowerInvariant(), "not requested");
        Assert.IsNotNull(refusal.NextEligibleCheckAtUtc, "The same source is not asked again at once.");
    }

    public async ValueTask DisposeAsync()
    {
        await Harness.DisposeAsync();
        await _fixture.DisposeAsync();
    }
}
