using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The background pipeline against PostgreSQL with one scriptable external source and no built-in source: awaiting-source
/// capacity, the workflow limit and the queue pause. Each test has its own database.
/// </summary>
internal sealed class WorkflowRig : IAsyncDisposable
{
    private WorkflowRig(WebTestFixture fixture, WaitingHarness harness)
    {
        Fixture = fixture;
        Harness = harness;
    }

    public WebTestFixture Fixture { get; }

    public WaitingHarness Harness { get; }

    public static async Task<WorkflowRig> CreateAsync(Action<IServiceCollection>? configure = null)
    {
        var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var harness = await WaitingHarness.CreateAsync(fixture, configure: services =>
        {
            services.RemoveAll<IAutomaticDirectAcquisitionProvider>();
            configure?.Invoke(services);
        });
        return new WorkflowRig(fixture, harness);
    }

    /// <summary>A source that has exactly one strong copy of every book.</summary>
    public void SourceHasCopies() => Harness.Client.Script =
        search => [WaitingRecheckClient.Identifier("the-copy", search)];

    public void SourceHasNothing() => Harness.Client.Script = _ => [];

    public async Task<BookRequestResponse> NewRequestAsync()
    {
        var works = await WorksAsync(Fixture, Harness.Admin, 1);
        return await RequestAsync(Harness.Admin, works[0]);
    }

    public async Task RecheckEverythingAsync()
    {
        await Harness.MakeEverythingDueAsync();
        await Harness.RecheckAsync();
    }

    public async Task<RequestFormat> FormatAsync(BookRequestResponse request) => await Harness.ReadAsync(database =>
        database.RequestFormats.AsNoTracking().SingleAsync(format => format.Id == request.Formats.Single().FormatId));

    public Task<int> JobCountAsync() => Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync());

    public Task<int> AttemptCountAsync(BookRequestResponse request) => Harness.ReadAsync(database =>
        database.ProviderAttempts.CountAsync(attempt => attempt.RequestId == request.Id));

    public Task<int> ChargeCountAsync() => Harness.ReadAsync(database => database.AcquisitionCharges.CountAsync());

    public async Task<int> ActiveWorkflowsAsync() => (await CapacityAsync(Harness.Admin)).ActiveWorkflows;

    public async Task CancelAsync(BookRequestResponse request) =>
        (await Harness.Admin.PostAsJsonAsync($"/api/v1/requests/{request.Id}/transitions",
            new ChangeBookRequestStatusRequest("Cancelled", null))).EnsureSuccessStatusCode();

    public async ValueTask DisposeAsync()
    {
        await Harness.DisposeAsync();
        await Fixture.DisposeAsync();
    }
}

[TestClass]
public sealed class AwaitingSourceEndpointTests
{
    [TestMethod]
    public async Task AnUnavailableBookStopsUsingCapacityButStaysOpenAndRechecked()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        await SetLimitsAsync(rig.Harness.Admin, Limits(globalOutstanding: 1, userOutstanding: 1, userQuota: 5));
        rig.SourceHasNothing();
        var request = await rig.NewRequestAsync();
        var before = await CapacityAsync(rig.Harness.Admin);
        Assert.AreEqual(1, before.Actionable, "Awaiting its first search, it counts.");

        await rig.Harness.RecheckAsync();

        Assert.IsNotNull((await rig.FormatAsync(request)).AwaitingSourceSinceUtc);
        var capacity = await CapacityAsync(rig.Harness.Admin);
        Assert.AreEqual(1, capacity.AwaitingSource);
        Assert.AreEqual(0, capacity.Actionable);
        Assert.AreEqual(0, capacity.GlobalOutstandingUsed);
        Assert.AreEqual(1, (await MyAllowanceAsync(rig.Harness.Admin)).AwaitingSource);
        var mine = await rig.Harness.Admin.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests");
        var shown = mine!.Active.Single();
        Assert.AreEqual("PendingAcquisition", shown.Status, "No new request status is introduced.");
        Assert.AreEqual("AwaitingSource", shown.Formats.Single().ProgressCode);

        // Still on the ordinary schedule, and a second hard-to-find book is accepted in the place it freed.
        var searches = rig.Harness.Client.SearchCount;
        await rig.RecheckEverythingAsync();
        Assert.IsGreaterThan(searches, rig.Harness.Client.SearchCount);
        await rig.NewRequestAsync();
        Assert.AreEqual(2, await rig.ChargeCountAsync());
    }

    [TestMethod]
    [DataRow("server-error")]
    [DataRow("authentication")]
    [DataRow("timeout")]
    [DataRow("rate-limited")]
    [DataRow("degraded-health")]
    [DataRow("unreachable-health")]
    [DataRow("partial-answer")]
    public async Task AnythingShortOfACompleteHealthySearchKeepsUsingCapacity(string failure)
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasNothing();
        switch (failure)
        {
            case "server-error":
                rig.Harness.Client.Script = _ => throw new HttpRequestException("boom", null, HttpStatusCode.InternalServerError);
                break;
            case "authentication":
                rig.Harness.Client.Script = _ => throw new HttpRequestException("denied", null, HttpStatusCode.Unauthorized);
                break;
            case "timeout":
                rig.Harness.Client.Script = _ => throw new TaskCanceledException("timed out");
                break;
            case "rate-limited":
                rig.Harness.Client.Script = _ => throw new ExternalProviderRateLimitedException(
                    HttpStatusCode.TooManyRequests, TimeSpan.FromMinutes(1));
                break;
            case "degraded-health":
                // The dangerous case: a successful, empty answer from a source whose own search is broken.
                rig.Harness.Client.Health = () => new ExternalProviderHealth(
                    ProviderHealthStatus.Degraded, ProviderOperationalStatus.Degraded, ProviderOperationalStatus.Available);
                break;
            case "unreachable-health":
                rig.Harness.Client.Health = () => ExternalProviderHealth.Unreachable;
                break;
            default:
                rig.Harness.Client.Script = _ => new PartialSearchResults<ExternalProviderCandidate>([]);
                break;
        }

        var request = await rig.NewRequestAsync();

        await rig.Harness.RecheckAsync();

        Assert.IsGreaterThan(0, await rig.AttemptCountAsync(request), "The search ran.");
        Assert.IsNull((await rig.FormatAsync(request)).AwaitingSourceSinceUtc, failure);
        Assert.AreEqual(1, (await CapacityAsync(rig.Harness.Admin)).Actionable);
        Assert.IsFalse(await rig.Harness.ReadAsync(database =>
            database.ProviderAttempts.AnyAsync(attempt => attempt.FoundNoEligibleSource)));
    }

    [TestMethod]
    public async Task ALaterOutageDoesNotTakeBackCapacityThatWasAlreadyReleased()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasNothing();
        var request = await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();

        rig.Harness.Client.Script = _ => throw new HttpRequestException("down", null, HttpStatusCode.ServiceUnavailable);
        await rig.RecheckEverythingAsync();

        Assert.IsNotNull((await rig.FormatAsync(request)).AwaitingSourceSinceUtc);
    }

    [TestMethod]
    public async Task ASourceFoundLaterTakesCapacityBackAndUsesNoMoreQuota()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        await SetLimitsAsync(rig.Harness.Admin, Limits(userQuota: 1));
        rig.SourceHasNothing();
        var request = await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();

        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        await rig.RecheckEverythingAsync();

        Assert.IsNull((await rig.FormatAsync(request)).AwaitingSourceSinceUtc);
        Assert.AreEqual(1, await rig.JobCountAsync());
        Assert.AreEqual(1, await rig.ChargeCountAsync());
        Assert.AreEqual(1, (await CapacityAsync(rig.Harness.Admin)).GlobalOutstandingUsed);
    }

    [TestMethod]
    public async Task WithNoCapacityADiscoveryWaitsRecordingNothingAndProceedsOnceThereIsRoom()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        await SetLimitsAsync(rig.Harness.Admin, Limits(globalOutstanding: 1));
        rig.SourceHasNothing();
        var waiting = await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();
        var other = await rig.NewRequestAsync();
        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        var attempts = await rig.AttemptCountAsync(waiting);

        await rig.RecheckEverythingAsync();
        await rig.RecheckEverythingAsync();

        Assert.AreEqual(1, await rig.JobCountAsync(), "Only the request that already held the place started.");
        Assert.AreEqual(attempts, await rig.AttemptCountAsync(waiting), "A deferral records nothing and does not search.");
        var format = await rig.FormatAsync(waiting);
        Assert.IsNotNull(format.AwaitingSourceSinceUtc);
        Assert.AreEqual(RequestFormatStatus.Requested, format.Status);

        await rig.CancelAsync(other);
        await rig.RecheckEverythingAsync();

        Assert.AreEqual(2, await rig.JobCountAsync());
        Assert.IsNull((await rig.FormatAsync(waiting)).AwaitingSourceSinceUtc);
        Assert.AreEqual(2, await rig.ChargeCountAsync(), "One charge per request, whatever happened since.");
    }

    [TestMethod]
    public async Task SimultaneousDiscoveriesNeverExceedTheLimit()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasNothing();
        var requests = new List<BookRequestResponse>();
        for (var index = 0; index < 6; index++) requests.Add(await rig.NewRequestAsync());
        await rig.Harness.RecheckAsync();
        Assert.AreEqual(6, (await CapacityAsync(rig.Harness.Admin)).AwaitingSource);
        await SetLimitsAsync(rig.Harness.Admin, Limits(globalOutstanding: 2));

        // Six independent scopes all take a place back at once, as six discoveries would.
        var results = await Task.WhenAll(requests.Select(request => Task.Run(async () =>
        {
            await using var scope = rig.Harness.Factory.Services.CreateAsyncScope();
            var loaded = await scope.ServiceProvider.GetRequiredService<IRequestRepository>()
                .FindRequestForAdminAsync(request.Id, CancellationToken.None);
            return await scope.ServiceProvider.GetRequiredService<AcquisitionAdmissionService>()
                .TryResumeAsync(loaded!.Formats.Single(), CancellationToken.None);
        })));

        Assert.AreEqual(2, results.Count(resumed => resumed));
        var capacity = await CapacityAsync(rig.Harness.Admin);
        Assert.AreEqual(2, capacity.Actionable);
        Assert.AreEqual(4, capacity.AwaitingSource);
    }

    [TestMethod]
    public async Task AFailedDownloadKeepsItsPlaceEvenWhenNothingElseCanBeFound()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        var request = await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();
        rig.Harness.Client.KeepJobsRunning = false;
        rig.Harness.Client.FailingReferences.UnionWith(rig.Harness.Client.SubmittedCandidates);
        await rig.Harness.PollAsync();

        rig.SourceHasNothing();
        await rig.RecheckEverythingAsync();

        var format = await rig.FormatAsync(request);
        Assert.IsNotNull(format.AcquisitionFailedAtUtc);
        Assert.IsNull(format.AwaitingSourceSinceUtc);
        var capacity = await CapacityAsync(rig.Harness.Admin);
        Assert.AreEqual(1, capacity.GlobalOutstandingUsed);
        Assert.AreEqual(1, capacity.UnresolvedFailures);
        Assert.AreEqual(1, await rig.ChargeCountAsync(), "A retry never charges again.");
    }

    [TestMethod]
    public async Task ABuiltInSourceThatIsOnButNotReadyKeepsTheBookCounted()
    {
        var builtIn = new ScriptedBuiltInSource();
        await using var rig = await WorkflowRig.CreateAsync(services =>
            services.AddSingleton<IAutomaticDirectAcquisitionProvider>(builtIn));
        rig.SourceHasNothing();
        var request = await rig.NewRequestAsync();

        await BuiltInPassAsync(rig);
        await rig.Harness.RecheckAsync();
        Assert.IsNull((await rig.FormatAsync(request)).AwaitingSourceSinceUtc, "A catalogue still importing has not answered.");

        builtIn.Ready = true;
        await BuiltInPassAsync(rig);

        Assert.IsNotNull((await rig.FormatAsync(request)).AwaitingSourceSinceUtc);
    }

    [TestMethod]
    public async Task ABuiltInSourceReturningUnreadableDataIsRecordedAsFailedAndDoesNotStallThePass()
    {
        var builtIn = new ScriptedBuiltInSource { Ready = true, Error = new InvalidDataException("unexpected response") };
        await using var rig = await WorkflowRig.CreateAsync(services =>
            services.AddSingleton<IAutomaticDirectAcquisitionProvider>(builtIn));
        var first = await rig.NewRequestAsync();
        var second = await rig.NewRequestAsync();

        await BuiltInPassAsync(rig);

        Assert.AreEqual(1, await rig.AttemptCountAsync(first));
        Assert.AreEqual(1, await rig.AttemptCountAsync(second));
        Assert.IsNull((await rig.FormatAsync(first)).AwaitingSourceSinceUtc);
    }

    private static async Task BuiltInPassAsync(WorkflowRig rig)
    {
        await using var scope = rig.Harness.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AutomaticRequestFulfillmentService>()
            .ProcessPendingAsync(CancellationToken.None);
    }

    private sealed class ScriptedBuiltInSource : IAutomaticDirectAcquisitionProvider
    {
        public bool Ready { get; set; }

        public Exception? Error { get; set; }

        public string Id => "scripted-built-in";

        public Task<bool> IsReadyAsync(CancellationToken cancellationToken) => Task.FromResult(Ready);

        public Task<IReadOnlyList<FulfillmentOption>> FindDirectAcquisitionsAsync(
            Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken) =>
            Error is null
                ? Task.FromResult<IReadOnlyList<FulfillmentOption>>([])
                : Task.FromException<IReadOnlyList<FulfillmentOption>>(Error);

        public Task<IReadOnlyList<FulfillmentOption>> FindDirectAcquisitionsAsync(
            BookIdentity identity, RequestMediaType mediaType,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FulfillmentOption>>([]);

        public Task<IReadOnlyList<DirectAcquisitionFile>> FetchAsync(
            FulfillmentOption fulfillmentOption, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

[TestClass]
public sealed class AcquisitionConcurrencyAndPauseEndpointTests
{
    [TestMethod]
    public async Task OnlyTheConfiguredNumberOfWorkflowsRunAndTheQueueAdvancesAsSlotsFree()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        await SetLimitsAsync(rig.Harness.Admin, Limits(concurrency: 1));
        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        var first = await rig.NewRequestAsync();
        var second = await rig.NewRequestAsync();

        await rig.Harness.RecheckAsync();
        await rig.RecheckEverythingAsync();

        Assert.AreEqual(1, await rig.JobCountAsync());
        Assert.AreEqual(1, await rig.ActiveWorkflowsAsync());
        Assert.AreEqual(0, Math.Min(await rig.AttemptCountAsync(first), await rig.AttemptCountAsync(second)),
            "The queued request is not searched and nothing is recorded for it.");
        Assert.AreEqual(1, (await CapacityAsync(rig.Harness.Admin)).Queued);

        rig.Harness.Client.KeepJobsRunning = false;
        await rig.Harness.PollAsync();
        Assert.AreEqual(0, await rig.ActiveWorkflowsAsync());
        rig.Harness.Client.KeepJobsRunning = true;
        await rig.Harness.RecheckAsync();

        Assert.AreEqual(2, await rig.JobCountAsync());
    }

    [TestMethod]
    public async Task RunningJobsStillHoldTheirSlotsAfterARestartAndALowerLimitStopsOnlyNewWork()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        await SetLimitsAsync(rig.Harness.Admin, Limits(concurrency: 2));
        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        for (var index = 0; index < 3; index++) await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();
        Assert.AreEqual(2, await rig.JobCountAsync());
        await SetLimitsAsync(rig.Harness.Admin, Limits(concurrency: 1));

        // A new host over the same database: its in-process leases are empty, the jobs still hold their slots.
        await using var restarted = rig.Fixture.RestartHost();
        await using (var scope = restarted.Services.CreateAsyncScope())
        {
            var gate = scope.ServiceProvider.GetRequiredService<AcquisitionWorkflowGate>();
            Assert.HasCount(2, await gate.ListActiveAsync(CancellationToken.None));
            using var start = await gate.TryStartAsync(Guid.NewGuid(), CancellationToken.None);
            Assert.AreEqual(WorkflowStartBlock.AtCapacity, start.Block);
        }

        await rig.RecheckEverythingAsync();

        Assert.AreEqual(2, await rig.JobCountAsync());
        Assert.AreEqual(2, await rig.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync(
            job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Running)), "Nothing running was stopped.");
    }

    [TestMethod]
    [DataRow(true, true, true, true, DisplayName = "Accept on, process on: normal")]
    [DataRow(false, true, false, true, DisplayName = "Accept off, process on: drain")]
    [DataRow(true, false, true, false, DisplayName = "Accept on, process off: hold")]
    [DataRow(false, false, false, false, DisplayName = "Accept off, process off: paused")]
    public async Task EachPauseCombinationAcceptsAndStartsAsDocumented(
        bool accept, bool process, bool newIsAccepted, bool workStarts)
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        var existing = await rig.NewRequestAsync();
        await SetControlAsync(rig.Harness.Admin, "accept-new-requests", accept);
        await SetControlAsync(rig.Harness.Admin, "process-queue", process);
        var works = await WorksAsync(rig.Fixture, rig.Harness.Admin, 1);

        var created = await PostRequestAsync(rig.Harness.Admin, works[0]);
        await rig.Harness.RecheckAsync();

        Assert.AreEqual(newIsAccepted ? HttpStatusCode.Created : HttpStatusCode.Conflict, created.StatusCode);
        Assert.AreEqual(workStarts ? (newIsAccepted ? 2 : 1) : 0, await rig.JobCountAsync());
        if (!workStarts) Assert.AreEqual(0, await rig.AttemptCountAsync(existing));
    }

    [TestMethod]
    public async Task PausingTheQueueLetsRunningDownloadsFinishAndResumingStartsEachRequestOnce()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasCopies();
        rig.Harness.Client.KeepJobsRunning = true;
        await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();
        var queued = await rig.NewRequestAsync();
        await SetControlAsync(rig.Harness.Admin, "process-queue", false);

        rig.Harness.Client.KeepJobsRunning = false;
        await rig.Harness.PollAsync();
        await rig.RecheckEverythingAsync();

        Assert.AreEqual(1, await rig.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync(
            job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Completed)));
        Assert.AreEqual(1, await rig.JobCountAsync());
        Assert.AreEqual(0, await rig.AttemptCountAsync(queued));

        await using var restarted = rig.Fixture.RestartHost();
        await using (var scope = restarted.Services.CreateAsyncScope())
        {
            Assert.IsFalse(await scope.ServiceProvider.GetRequiredService<AcquisitionWorkflowGate>()
                .CanStartAnyAsync(CancellationToken.None), "The pause survives a restart.");
        }

        await SetControlAsync(rig.Harness.Admin, "process-queue", true);
        rig.Harness.Client.KeepJobsRunning = true;
        await rig.Harness.RecheckAsync();
        await rig.Harness.RecheckAsync();

        Assert.AreEqual(2, await rig.JobCountAsync());
    }

    [TestMethod]
    public async Task APausedQueueAlsoHoldsBackTheRetryAfterAFailedDownload()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.Harness.Client.Script = search =>
        [
            WaitingRecheckClient.Identifier("copy-a", search),
            WaitingRecheckClient.Identifier("copy-b", search)
        ];
        rig.Harness.Client.KeepJobsRunning = true;
        await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();
        await SetControlAsync(rig.Harness.Admin, "process-queue", false);
        rig.Harness.Client.KeepJobsRunning = false;
        rig.Harness.Client.FailingReferences.UnionWith(rig.Harness.Client.SubmittedCandidates);

        await rig.Harness.PollAsync();
        await rig.RecheckEverythingAsync();
        Assert.HasCount(1, rig.Harness.Client.SubmittedCandidates);

        await SetControlAsync(rig.Harness.Admin, "process-queue", true);
        await rig.RecheckEverythingAsync();

        Assert.HasCount(2, rig.Harness.Client.SubmittedCandidates);
        Assert.AreEqual(1, await rig.ChargeCountAsync(), "Provider fallback uses no more quota.");
    }

    [TestMethod]
    public async Task AnAdministratorsManualFetchRespectsThePauseAndRecordsNothing()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        var request = await rig.NewRequestAsync();
        await SetControlAsync(rig.Harness.Admin, "process-queue", false);
        var before = await RowCountsAsync(rig.Harness.Factory.Services);

        var response = await rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{request.Formats.Single().FormatId}/direct-acquisitions/waiting-source/copy-1",
            content: null);

        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.Contains("paused", await response.Content.ReadAsStringAsync());
        Assert.AreEqual(before, await RowCountsAsync(rig.Harness.Factory.Services));
        Assert.HasCount(0, rig.Harness.Client.SubmittedCandidates);
    }
}
