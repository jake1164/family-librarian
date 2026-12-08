using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

// Every path that can start a download while a provider job holds the format, and what happens once the hold ends.
// Each case has its own database.

/// <summary>Choosing a copy while another is approved must not use up the choice.</summary>
[TestClass]
public sealed class ApprovalHoldChoiceEndpointTests
{
    [TestMethod]
    [DataRow(false, DisplayName = "the requester's answer")]
    [DataRow(true, DisplayName = "an administrator's reviewed copy")]
    public async Task AChoiceMadeDuringAHoldStaysOpenAndWorksAfterIt(bool asAdministrator)
    {
        await using var scenario = await HoldScenario.CreateAsync();
        var candidateId = await scenario.OpenAChoiceAsync();
        await scenario.ApproveAnotherCopyAsync();
        var path = asAdministrator
            ? $"/api/v1/admin/requests/{scenario.Request.Id}/needs-review/resolve"
            : $"/api/v1/requests/{scenario.Request.Id}/needs-review/resolve";

        var refused = await scenario.Harness.Admin.PostAsJsonAsync(path, new ResolveNeedsReviewRequest(candidateId));

        var body = await refused.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode, body);
        StringAssert.Contains(body, "still open");
        StringAssert.Contains(body, "another copy");
        await scenario.AssertChoiceStillOpenAsync(candidateId);

        await scenario.EndTheApprovalAsync();
        scenario.OfferTheCollection();
        (await scenario.Harness.Admin.PostAsJsonAsync(path, new ResolveNeedsReviewRequest(candidateId)))
            .EnsureSuccessStatusCode();
        CollectionAssert.AreEqual(new List<string> { "approved-copy", "collection" }, scenario.Harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task ASavedPreferenceDoesNotUseUpTheQuestionDuringAHold()
    {
        await using var scenario = await HoldScenario.CreateAsync();
        var candidateId = await scenario.OpenAChoiceAsync();
        await scenario.ApproveAnotherCopyAsync();
        await scenario.Harness.ReadAsync(async database =>
        {
            var requester = (await database.BookRequests.Include(request => request.Participants).SingleAsync())
                .Participants.Single().UserId;
            database.Add(new RequesterAcquisitionPreference(
                requester, RequesterAcquisitionPreferenceKind.AcceptCollectionsContaining, string.Empty, DateTimeOffset.UtcNow));
            await database.SaveChangesAsync();
            return 0;
        });

        Assert.IsFalse(await scenario.AcceptBySavedPreferencesAsync());
        await scenario.AssertChoiceStillOpenAsync(candidateId);

        await scenario.EndTheApprovalAsync();
        scenario.OfferTheCollection();
        Assert.IsTrue(await scenario.AcceptBySavedPreferencesAsync());
        CollectionAssert.AreEqual(new List<string> { "approved-copy", "collection" }, scenario.Harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task ARecheckThatMeetsAnApprovalNotYetPolledLeavesTheOpenChoiceAlone()
    {
        await using var scenario = await HoldScenario.CreateAsync();
        var candidateId = await scenario.OpenAChoiceAsync();
        await scenario.StartAnotherCopyAsync();
        scenario.ReportWithoutPolling(ProviderAuthorizationState.Active);
        scenario.Harness.Client.Script = search => [WaitingRecheckClient.Identifier("standalone", search)];

        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();

        await scenario.AssertChoiceStillOpenAsync(candidateId);
        Assert.AreEqual(0, await scenario.Harness.ReadAsync(database =>
            database.NotificationEvents.CountAsync(item => item.Category == "request.review_withdrawn")));
        CollectionAssert.AreEqual(new List<string> { "approved-copy" }, scenario.Harness.Client.SubmittedCandidates);
    }
}

/// <summary>The background passes while a format is held, and after the hold ends.</summary>
[TestClass]
public sealed class ApprovalHoldBackgroundEndpointTests
{
    [TestMethod]
    public async Task TheBuiltInPassLeavesAHeldFormatAloneAndResumesAfterwards()
    {
        var builtIn = new TimingBuiltInSource { Offers = true, Deliver = () => EpubTestFixture.BuildMinimalEpubBytes() };
        await using var scenario = await HoldScenario.CreateAsync(builtIn);
        await scenario.ApproveAnotherCopyAsync();

        await scenario.BuiltInPassAsync();
        Assert.AreEqual(0, builtIn.Searches);

        await scenario.EndTheApprovalAsync();
        await scenario.BuiltInPassAsync();
        Assert.AreEqual(1, builtIn.Fetches);
    }

    [TestMethod]
    public async Task ABuiltInPassThatMeetsAnApprovalNotYetPolledRecordsNothingThatWouldDelayItLater()
    {
        var builtIn = new TimingBuiltInSource { Offers = true, Deliver = () => EpubTestFixture.BuildMinimalEpubBytes() };
        await using var scenario = await HoldScenario.CreateAsync(builtIn);
        await scenario.StartAnotherCopyAsync();
        scenario.ReportWithoutPolling(ProviderAuthorizationState.Active);

        await scenario.BuiltInPassAsync();

        Assert.AreEqual(0, builtIn.Fetches);
        Assert.AreEqual(0, await scenario.Harness.ReadAsync(database =>
            database.ProviderAttempts.CountAsync(attempt => attempt.ProviderId == "scripted-built-in")));

        scenario.ReportWithoutPolling(ProviderAuthorizationState.Ended);
        await scenario.BuiltInPassAsync();
        Assert.AreEqual(1, builtIn.Fetches);
    }

    [TestMethod]
    [DataRow("cancelled-by-an-administrator")]
    [DataRow("cancelled-at-the-provider")]
    [DataRow("failed-at-the-provider")]
    [DataRow("approval-expired")]
    public async Task NormalAcquisitionResumesAfterTheHoldEnds(string how)
    {
        await using var scenario = await HoldScenario.CreateAsync();
        var jobId = await scenario.ApproveAnotherCopyAsync();
        var client = scenario.Harness.Client;
        client.Script = search => [WaitingRecheckClient.Identifier("normal-copy", search)];
        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();
        CollectionAssert.AreEqual(new List<string> { "approved-copy" }, client.SubmittedCandidates, "Held.");

        switch (how)
        {
            case "cancelled-by-an-administrator":
                Assert.AreEqual(HttpStatusCode.Accepted, (await scenario.Harness.Admin.PostAsync(
                    $"/api/v1/admin/requests/provider-interactions/{jobId}/cancel", null)).StatusCode);
                client.StatusOverride = id => new ExternalProviderJobStatus(
                    id, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null,
                    new ProviderAuthorization(ProviderAuthorizationState.Ended));
                await scenario.Harness.PollAsync();
                break;
            case "cancelled-at-the-provider":
            case "failed-at-the-provider":
                var state = how == "failed-at-the-provider"
                    ? ProviderAcquisitionJobLifecycleState.Failed
                    : ProviderAcquisitionJobLifecycleState.Cancelled;
                client.StatusOverride = id => new ExternalProviderJobStatus(
                    id, state, null, null, null,
                    state == ProviderAcquisitionJobLifecycleState.Failed
                        ? new ProviderJobError("TRANSFER_FAILED", "It did not arrive.", false, null, null)
                        : null,
                    null);
                await scenario.Harness.PollAsync();
                break;
            default:
                client.StatusOverride = id => HoldScenario.Waiting(
                    id, ProviderAuthorizationState.Active, DateTimeOffset.UtcNow.AddMinutes(-1));
                await scenario.Harness.PollAsync();
                break;
        }

        await scenario.Harness.MakeEverythingDueAsync();
        await scenario.Harness.RecheckAsync();

        CollectionAssert.Contains(client.SubmittedCandidates, "normal-copy");
    }

    [TestMethod]
    public async Task AnApprovalLearnedOfWhileAnotherDownloadRunsIsRecordedOnce()
    {
        await using var scenario = await HoldScenario.CreateAsync();
        await scenario.StartAnotherCopyAsync();
        await scenario.StartAsync("competing-copy");
        var first = await scenario.JobAsync("approved-copy");
        scenario.Harness.Client.StatusOverride = id => id == first.ProviderJobId
            ? HoldScenario.Waiting(id, ProviderAuthorizationState.Active, DateTimeOffset.UtcNow.AddHours(1))
            : new ExternalProviderJobStatus(id, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 0);

        await scenario.Harness.PollAsync();
        await scenario.Harness.PollAsync();

        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.AuditEvents.CountAsync(
            entry => entry.Action == AuditActions.ProviderApprovalCompetingDownload)));
        // Administrators are told once, in neutral words, and the notification opens the request.
        var told = (await scenario.Harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.Category == "request.approval_conflict").ToListAsync())).Single();
        Assert.AreEqual(FamilyLibrarian.Domain.Notifications.NotificationAudience.AdminBroadcast, told.Audience);
        Assert.AreEqual(scenario.Request.Id.ToString(), told.SubjectId);
        StringAssert.Contains(told.Detail, "may not be recovered");
    }
}

/// <summary>One request, with a source that can report an approval for one of its jobs.</summary>
internal sealed class HoldScenario : IAsyncDisposable
{
    private readonly WebTestFixture _fixture;
    private BookRequestResponse? _request;

    private HoldScenario(WebTestFixture fixture, WaitingHarness harness)
    {
        _fixture = fixture;
        Harness = harness;
    }

    public WaitingHarness Harness { get; }

    public BookRequestResponse Request => _request!;

    private Guid FormatId => Request.Formats.Single().FormatId;

    public static async Task<HoldScenario> CreateAsync(TimingBuiltInSource? builtIn = null)
    {
        var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var harness = await WaitingHarness.CreateAsync(fixture, configure: services =>
        {
            services.RemoveAll<IAutomaticDirectAcquisitionProvider>();
            if (builtIn is null) return;
            services.AddSingleton<IDirectAcquisitionProvider>(builtIn);
            services.AddSingleton<IAutomaticDirectAcquisitionProvider>(builtIn);
        });
        await SupervisedSetup.DeclareAsync(harness, (await SupervisedSetup.ProviderAsync(harness)).Id);
        var scenario = new HoldScenario(fixture, harness);
        scenario._request = await harness.RequestHobbitAsync();
        return scenario;
    }

    public static ExternalProviderJobStatus Waiting(
        string jobId, ProviderAuthorizationState state, DateTimeOffset? expiresAtUtc) => new(
        jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
        new ProviderInteraction("external-action", "Waiting.", null, true, null), null, null, 0,
        new ProviderAuthorization(state, ExpiresAtUtc: expiresAtUtc));

    private static ExternalProviderCandidate Collection()
    {
        var collection = WaitingRecheckClient.Collection("collection");
        return collection with { Work = collection.Work with { Title = "The Hobbit / Another Novel" } };
    }

    public void OfferTheCollection() => Harness.Client.Script = _ => [Collection()];

    /// <summary>A scheduled search leaves a question about a collection that contains the book.</summary>
    public async Task<Guid> OpenAChoiceAsync()
    {
        OfferTheCollection();
        await Harness.RecheckAsync();
        var request = await Harness.ReadAsync(database =>
            database.BookRequests.Include(item => item.ReviewCandidates).SingleAsync());
        Assert.AreEqual(AcquisitionQuestionKind.CollectionContaining, request.QuestionKind);
        return request.ReviewCandidates.Single().Id;
    }

    public async Task AssertChoiceStillOpenAsync(Guid candidateId)
    {
        var request = await Harness.ReadAsync(database =>
            database.BookRequests.Include(item => item.ReviewCandidates).SingleAsync());
        Assert.AreEqual(RequestStatus.NeedsReview, request.Status);
        Assert.AreEqual(candidateId, request.ReviewCandidates.Single().Id);
        Assert.IsNotNull(request.QuestionKind);
    }

    public async Task StartAsync(string reference)
    {
        Harness.Client.Script = search => [WaitingRecheckClient.Identifier(reference, search)];
        var response = await Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{Request.Id}/formats/{FormatId}/direct-acquisitions/waiting-source/{reference}" +
            "?confirmLowConfidenceMatch=true", null);
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>A second copy is requested and is waiting at the source, with no approval yet.</summary>
    public async Task StartAnotherCopyAsync()
    {
        await StartAsync("approved-copy");
        Harness.Client.StatusOverride = id => Waiting(id, ProviderAuthorizationState.None, null);
        await Harness.PollAsync();
    }

    /// <summary>That copy is approved and Family Librarian has learned of it. Returns the job's id.</summary>
    public async Task<Guid> ApproveAnotherCopyAsync()
    {
        await StartAnotherCopyAsync();
        Harness.Client.StatusOverride = id =>
            Waiting(id, ProviderAuthorizationState.Active, DateTimeOffset.UtcNow.AddHours(1));
        await Harness.PollAsync();
        var job = await JobAsync("approved-copy");
        Assert.AreEqual(ProviderJobFormatHold.Approved, job.FormatHold);
        return job.Id;
    }

    public void ReportWithoutPolling(ProviderAuthorizationState state) =>
        Harness.Client.StatusOverride = id => Waiting(
            id, state, state == ProviderAuthorizationState.Active ? DateTimeOffset.UtcNow.AddHours(1) : null);

    public async Task EndTheApprovalAsync()
    {
        ReportWithoutPolling(ProviderAuthorizationState.Ended);
        await Harness.PollAsync();
    }

    public Task<ProviderAcquisitionJob> JobAsync(string reference) =>
        Harness.ReadAsync(database => database.ProviderAcquisitionJobs.AsNoTracking()
            .SingleAsync(job => job.CandidateReference == reference));

    public async Task BuiltInPassAsync()
    {
        await using var scope = Harness.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AutomaticRequestFulfillmentService>()
            .ProcessPendingAsync(CancellationToken.None);
    }

    public async Task<bool> AcceptBySavedPreferencesAsync()
    {
        await using var scope = Harness.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AutomaticRequestFulfillmentService>()
            .AcceptBySavedPreferencesAsync(Request.Id, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await Harness.DisposeAsync();
        await _fixture.DisposeAsync();
    }
}
