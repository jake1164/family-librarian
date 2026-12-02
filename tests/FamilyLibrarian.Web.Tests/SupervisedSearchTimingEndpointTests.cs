using System.Net;
using System.Net.Http.Json;
using System.Text;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

// The grace period is only for normal sources that are still inconclusive. Every case runs the real normal passes and
// then one supervised pass; each has its own database. The one external source is both a normal source (an ordinary
// search) and the supervised one (a flagged search), unless a case takes it out of the normal schedule.

/// <summary>A normal source with nothing left to try never makes a request wait for the grace period.</summary>
[TestClass]
public sealed class SupervisedSearchExhaustionEndpointTests
{
    [TestMethod]
    [DataRow("no-normal-source")]
    [DataRow("searched-and-empty")]
    [DataRow("failed-copy-is-all-there-is")]
    [DataRow("attempt-limit-spent-by-failed-downloads")]
    [DataRow("attempt-limit-spent-on-a-wrong-book")]
    [DataRow("attempt-limit-spent-on-a-damaged-file")]
    [DataRow("wrong-book-then-nothing-else")]
    [DataRow("built-in-download-failed")]
    [DataRow("built-in-delivered-a-wrong-book")]
    [DataRow("built-in-delivered-a-damaged-file")]
    [DataRow("built-in-empty-and-external-spent")]
    public async Task ASupervisedSearchRunsWithoutWaitingForTheGracePeriod(string how)
    {
        var builtIn = new TimingBuiltInSource();
        await using var scenario = await TimingScenario.CreateAsync(how.StartsWith("built-in", StringComparison.Ordinal) ? builtIn : null);
        var rig = scenario.Rig;
        switch (how)
        {
            case "no-normal-source":
                await scenario.RemoveFromNormalScheduleAsync();
                await scenario.RequestAsync();
                break;
            case "searched-and-empty":
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                break;
            case "failed-copy-is-all-there-is":
                scenario.NormalCopies("copy-a");
                await scenario.RequestAsync();
                await scenario.FailTheDownloadAsync();
                await scenario.NothingYetAsync("A failed copy with attempts left has more to try until the next look.");
                await rig.RecheckEverythingAsync();
                break;
            case "attempt-limit-spent-by-failed-downloads":
                await scenario.LimitAttemptsAsync(1);
                scenario.NormalCopies("copy-a");
                await scenario.RequestAsync();
                await scenario.FailTheDownloadAsync();
                break;
            case "attempt-limit-spent-on-a-wrong-book":
            case "attempt-limit-spent-on-a-damaged-file":
                await scenario.LimitAttemptsAsync(1);
                scenario.NormalCopies("copy-a");
                rig.Harness.Client.Output = how.EndsWith("book", StringComparison.Ordinal) ? WrongBook : Damaged;
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                await rig.Harness.PollAsync();
                break;
            case "wrong-book-then-nothing-else":
                scenario.NormalCopies("copy-a");
                rig.Harness.Client.Output = WrongBook;
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                await rig.Harness.PollAsync();
                await rig.RecheckEverythingAsync();
                break;
            case "built-in-download-failed":
            case "built-in-delivered-a-wrong-book":
            case "built-in-delivered-a-damaged-file":
                await scenario.RemoveFromNormalScheduleAsync();
                builtIn.Offers = true;
                builtIn.Deliver = how switch
                {
                    "built-in-delivered-a-wrong-book" => WrongBook,
                    "built-in-delivered-a-damaged-file" => Damaged,
                    _ => null
                };
                await scenario.RequestAsync();
                await scenario.NothingYetAsync("The built-in source has not been asked yet.");
                await scenario.BuiltInPassAsync();
                Assert.AreEqual(1, builtIn.Fetches, "The built-in source's copy was tried.");
                break;
            default:
                await scenario.LimitAttemptsAsync(1);
                scenario.NormalCopies("copy-a");
                await scenario.RequestAsync();
                await scenario.BuiltInPassAsync();
                await scenario.FailTheDownloadAsync();
                break;
        }

        await scenario.AssertSearchedNowAsync();
    }

    private static byte[] WrongBook() => EpubTestFixture.BuildMinimalEpubBytes("The Silmarillion");

    private static byte[] Damaged() => Encoding.UTF8.GetBytes("This is not a book file.");
}

/// <summary>While a normal source is unavailable, failing, unfinished or unasked, the grace period applies.</summary>
[TestClass]
public sealed class SupervisedSearchInconclusiveEndpointTests
{
    [TestMethod]
    [DataRow("daily-source-not-yet-asked")]
    [DataRow("weekly-source-not-yet-asked")]
    [DataRow("search-failed")]
    [DataRow("search-timed-out")]
    [DataRow("rate-limited")]
    [DataRow("health-degraded")]
    [DataRow("partial-answer")]
    [DataRow("download-still-running")]
    [DataRow("another-copy-left-to-try")]
    [DataRow("source-refused-the-download")]
    [DataRow("source-asked-to-slow-down")]
    [DataRow("built-in-not-ready")]
    [DataRow("built-in-search-failed")]
    [DataRow("one-source-spent-another-not-asked")]
    public async Task TheRequestWaitsForTheGracePeriodAndIsThenSearched(string how)
    {
        var builtIn = new TimingBuiltInSource();
        var needsBuiltIn = how.StartsWith("built-in", StringComparison.Ordinal) || how.StartsWith("one-source", StringComparison.Ordinal);
        await using var scenario = await TimingScenario.CreateAsync(needsBuiltIn ? builtIn : null);
        var rig = scenario.Rig;
        var client = rig.Harness.Client;
        switch (how)
        {
            case "daily-source-not-yet-asked":
                await scenario.RequestAsync();
                break;
            case "weekly-source-not-yet-asked":
                await scenario.SetScheduleAsync("Weekly");
                await scenario.RequestAsync();
                break;
            case "search-failed":
            case "search-timed-out":
            case "rate-limited":
                scenario.Normal(_ => throw (how switch
                {
                    "search-failed" => new HttpRequestException("down", null, HttpStatusCode.InternalServerError),
                    "search-timed-out" => new TaskCanceledException("timed out"),
                    _ => new ExternalProviderRateLimitedException(HttpStatusCode.TooManyRequests, TimeSpan.FromMinutes(1))
                }));
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                break;
            case "health-degraded":
                client.Health = () => new ExternalProviderHealth(
                    ProviderHealthStatus.Degraded, ProviderOperationalStatus.Degraded, ProviderOperationalStatus.Available);
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                break;
            case "partial-answer":
                scenario.Normal(_ => new PartialSearchResults<ExternalProviderCandidate>([]));
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                break;
            case "download-still-running":
                scenario.NormalCopies("copy-a");
                client.KeepJobsRunning = true;
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                break;
            case "another-copy-left-to-try":
                scenario.NormalCopies("copy-a", "copy-b");
                await scenario.RequestAsync();
                await scenario.FailTheDownloadAsync();
                break;
            case "source-refused-the-download":
            case "source-asked-to-slow-down":
                scenario.NormalCopies("copy-a");
                var code = how.StartsWith("source-refused", StringComparison.Ordinal) ? "AUTH_REQUIRED" : "RATE_LIMITED";
                client.StatusOverride = jobId => new ExternalProviderJobStatus(
                    jobId, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
                    new ProviderJobError(code, "Not now.", false, null, null), null);
                await scenario.RequestAsync();
                await rig.Harness.RecheckAsync();
                await rig.Harness.PollAsync();
                break;
            case "built-in-not-ready":
                builtIn.Ready = false;
                await scenario.RequestAsync();
                await scenario.BuiltInPassAsync();
                await rig.Harness.RecheckAsync();
                break;
            case "built-in-search-failed":
                builtIn.SearchFails = true;
                await scenario.RequestAsync();
                await scenario.BuiltInPassAsync();
                await rig.Harness.RecheckAsync();
                break;
            default:
                await scenario.LimitAttemptsAsync(1);
                scenario.NormalCopies("copy-a");
                await scenario.RequestAsync();
                await scenario.FailTheDownloadAsync();
                break;
        }

        await scenario.NothingYetAsync("A normal source has not finished.");
        await SupervisedSetup.AgeRequestsAsync(rig.Harness, TimeSpan.FromMinutes(61));
        await scenario.AssertSearchedNowAsync();
    }

    [TestMethod]
    [DataRow("daily-source-not-yet-asked")]
    [DataRow("search-failed")]
    [DataRow("download-still-running")]
    public async Task AGracePeriodOfZeroDoesNotWaitForAnInconclusiveSource(string how)
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        var rig = scenario.Rig;
        if (how == "search-failed") scenario.Normal(_ => throw new HttpRequestException("down"));
        if (how == "download-still-running")
        {
            scenario.NormalCopies("copy-a");
            rig.Harness.Client.KeepJobsRunning = true;
        }

        await scenario.RequestAsync();
        if (how != "daily-source-not-yet-asked") await rig.Harness.RecheckAsync();

        await scenario.AssertSearchedNowAsync();
        Assert.AreEqual(0, (await SupervisedSetup.ProviderAsync(rig.Harness)).InconclusiveSourceGraceMinutes,
            "Zero is stored as chosen, not replaced by the default.");
    }
}

/// <summary>
/// A retry after a failed copy repeats only the searches that found something, so an empty answer leaves the source's
/// other searches unrun. They must be due at once, not a schedule away, and the retries must not restart the grace.
/// </summary>
[TestClass]
public sealed class SupervisedSearchRetryEndpointTests2
{
    [TestMethod]
    public async Task TheOtherSearchesRunAtTheNextPassAfterARetryFindsNothingAndThenTheSearchIsDue()
    {
        await using var scenario = await TimingScenario.CreateAsync();
        var rig = scenario.Rig;
        scenario.NormalCopies("copy-a");
        await scenario.RequestAsync();
        await scenario.FailTheDownloadAsync();
        scenario.NormalCopies();

        await rig.RecheckEverythingAsync();

        var latest = await rig.Harness.ReadAsync(database => database.ProviderAttempts.AsNoTracking()
            .OrderByDescending(attempt => attempt.AttemptedAtUtc).FirstAsync());
        Assert.AreEqual(ProviderAttemptOutcome.NoMatch, latest.Outcome);
        Assert.IsFalse(latest.FoundNoEligibleSource, "The retry did not search everything.");
        Assert.IsTrue(latest.NextEligibleCheckAtUtc <= DateTimeOffset.UtcNow, "Its other searches are eligible to run now.");
        await scenario.NothingYetAsync("The other searches have not run yet.");

        var searched = rig.Harness.Client.SearchCount;
        await rig.Harness.RecheckAsync();

        Assert.IsGreaterThan(searched + 1, rig.Harness.Client.SearchCount, "Every search form ran.");
        await scenario.AssertSearchedNowAsync();
    }

    [TestMethod]
    public async Task ARetryDoesNotRestartTheGracePeriod()
    {
        await using var scenario = await TimingScenario.CreateAsync();
        scenario.NormalCopies("copy-a", "copy-b");
        await scenario.RequestAsync();
        await SupervisedSetup.AgeRequestsAsync(scenario.Rig.Harness, TimeSpan.FromMinutes(61));

        await scenario.FailTheDownloadAsync();

        await scenario.AssertSearchedNowAsync();
    }

    [TestMethod]
    public async Task ADecisionAndItsDismissalDoNotRestartTheGracePeriod()
    {
        await using var scenario = await TimingScenario.CreateAsync();
        var rig = scenario.Rig;
        var collection = WaitingRecheckClient.Collection("collection");
        scenario.Normal(_ => [collection with { Work = collection.Work with { Title = "The Hobbit / Another Novel" } }]);
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        await SupervisedSetup.AgeRequestsAsync(rig.Harness, TimeSpan.FromMinutes(61));
        await scenario.NothingYetAsync("A question is open.");

        (await rig.Harness.Admin.PostAsJsonAsync($"/api/v1/requests/{scenario.Request.Id}/needs-review/resolve",
            new ResolveNeedsReviewRequest(null))).EnsureSuccessStatusCode();

        await scenario.AssertSearchedNowAsync();
    }
}

/// <summary>What holds a supervised search back even with no grace period, and what releases it.</summary>
[TestClass]
public sealed class SupervisedSearchBlockingEndpointTests
{
    [TestMethod]
    public async Task AnOpenRequesterQuestionHoldsTheSearch()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        var collection = WaitingRecheckClient.Collection("collection");
        scenario.Normal(_ => [collection with { Work = collection.Work with { Title = "The Hobbit / Another Novel" } }]);
        await scenario.RequestAsync();
        await scenario.Rig.Harness.RecheckAsync();
        Assert.IsNotNull(await scenario.Rig.Harness.ReadAsync(database =>
            database.BookRequests.Select(request => request.QuestionKind).SingleAsync()));

        await scenario.NothingYetAsync("A person has a choice to make.");
    }

    [TestMethod]
    public async Task ACopyAPersonCanStillChooseHoldsTheSearchEvenAfterTheAttemptLimitIsSpentAndIsLeftAlone()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        var rig = scenario.Rig;
        await scenario.LimitAttemptsAsync(1);
        scenario.NormalCopies("copy-a");
        await scenario.RequestAsync();
        await scenario.FailTheDownloadAsync();
        await rig.CancelAsync(scenario.Request);
        (await rig.Harness.Admin.PostAsJsonAsync($"/api/v1/requests/{scenario.Request.Id}/transitions",
            new ChangeBookRequestStatusRequest("PendingAcquisition", null))).EnsureSuccessStatusCode();
        // A different copy turns up in the new cycle. The limit was spent on the first, so it is put to a person.
        scenario.NormalCopies("copy-b");
        await rig.Harness.RecheckAsync();
        var kept = await rig.Harness.ReadAsync(async database =>
            (await database.BookRequests.Include(request => request.ReviewCandidates).SingleAsync()).ReviewCandidates
                .Select(candidate => candidate.ProviderResultId).ToList());
        CollectionAssert.AreEqual(new List<string> { "copy-b" }, kept);

        await scenario.NothingYetAsync("A copy is waiting for someone to choose it.");

        var after = await rig.Harness.ReadAsync(async database =>
            (await database.BookRequests.Include(request => request.ReviewCandidates).SingleAsync()).ReviewCandidates
                .Select(candidate => candidate.ProviderResultId).ToList());
        CollectionAssert.AreEqual(kept, after, "The review was not discarded.");

        // An administrator's own search is not held back by it.
        (await rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{scenario.Request.Formats.Single().FormatId}/supervised-searches",
            null)).EnsureSuccessStatusCode();
        Assert.IsTrue(rig.Harness.Client.Searches.Any(search => search.Fallback && search.AdministratorInitiated));
    }

    [TestMethod]
    public async Task ACopyWhoseSourceIsNoLongerThereDoesNotHoldTheSearch()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        var rig = scenario.Rig;
        scenario.Normal(_ => [WaitingRecheckClient.Collection("coll-1")]);
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        Assert.IsNull(await rig.Harness.ReadAsync(database => database.BookRequests.Select(request => request.QuestionKind).SingleAsync()));
        await scenario.NothingYetAsync("A copy is waiting for someone to choose it.");

        await rig.Harness.ReadAsync(database => database.RequestReviewCandidates.ExecuteUpdateAsync(
            set => set.SetProperty(candidate => candidate.ProviderId, "removed-source")));

        await scenario.AssertSearchedNowAsync();
    }

    [TestMethod]
    public async Task AnAdministratorSearchIgnoresAnOpenQuestion()
    {
        await using var scenario = await TimingScenario.CreateAsync();
        var collection = WaitingRecheckClient.Collection("collection");
        scenario.Normal(_ => [collection with { Work = collection.Work with { Title = "The Hobbit / Another Novel" } }]);
        await scenario.RequestAsync();
        await scenario.Rig.Harness.RecheckAsync();
        Assert.IsNotNull(await scenario.Rig.Harness.ReadAsync(database =>
            database.BookRequests.Select(request => request.QuestionKind).SingleAsync()));

        (await scenario.Rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{scenario.Request.Formats.Single().FormatId}/supervised-searches",
            null)).EnsureSuccessStatusCode();

        Assert.AreEqual(1, await scenario.Rig.Harness.ReadAsync(database => database.SupervisedSearches.CountAsync()));
    }

    [TestMethod]
    public async Task APausedQueueHoldsTheSearchUntilItResumes()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        await scenario.RequestAsync();
        await SetControlAsync(scenario.Rig.Harness.Admin, "process-queue", false);
        await scenario.NothingYetAsync("The queue is paused.");

        await SetControlAsync(scenario.Rig.Harness.Admin, "process-queue", true);

        await scenario.AssertSearchedNowAsync();
    }

    [TestMethod]
    public async Task AFullWorkflowLimitHoldsAnotherRequestsSearch()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        var rig = scenario.Rig;
        await SetLimitsAsync(rig.Harness.Admin, Limits(concurrency: 1));
        scenario.NormalCopies("copy-a");
        rig.Harness.Client.KeepJobsRunning = true;
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        var waiting = await rig.NewRequestAsync();

        await SupervisedSetup.PassAsync(rig.Harness);
        Assert.AreEqual(0, await SearchesForAsync(rig, waiting.Id), "The one slot is taken by the running download.");

        rig.Harness.Client.KeepJobsRunning = false;
        await rig.Harness.PollAsync();
        await SupervisedSetup.PassAsync(rig.Harness);
        Assert.AreEqual(1, await SearchesForAsync(rig, waiting.Id));
    }

    [TestMethod]
    public async Task WithNoRoomAWaitingFormatIsNotSearchedAndIsOnceThereIs()
    {
        await using var scenario = await TimingScenario.CreateAsync();
        var rig = scenario.Rig;
        await SetLimitsAsync(rig.Harness.Admin, Limits(globalOutstanding: 1));
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        var other = await rig.NewRequestAsync();

        await scenario.NothingYetAsync("The waiting format could not take a place back.");

        await rig.CancelAsync(other);
        await scenario.AssertSearchedNowAsync();

        // Losing the room again repeats nothing: the finished search is kept.
        await rig.NewRequestAsync();
        await SupervisedSetup.PassAsync(rig.Harness);
        Assert.AreEqual(1, await SearchesForAsync(rig, scenario.Request.Id));
    }

    [TestMethod]
    public async Task ARequestThatMustBeHandledByAPersonIsNeverSearched()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        await scenario.RequestAsync();
        await scenario.Rig.Harness.ReadAsync(async database =>
        {
            var tracked = await database.BookRequests.Include(item => item.Formats).Include(item => item.StatusHistory)
                .Include(item => item.Participants).SingleAsync();
            tracked.RequireVersionReview("Language", "Needs the German edition.", Guid.NewGuid(), DateTimeOffset.UtcNow);
            await database.SaveChangesAsync();
            return 0;
        });

        await scenario.NothingYetAsync("A librarian handles this one.");
    }

    [TestMethod]
    public async Task AFinishedSearchIsNotRepeatedAfterARestart()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        await scenario.RequestAsync();
        await scenario.AssertSearchedNowAsync();

        await using var restarted = scenario.Rig.Fixture.RestartHost();
        await using var scope = restarted.Services.CreateAsyncScope();
        var made = await scope.ServiceProvider.GetRequiredService<SupervisedSearchService>()
            .ProcessDueAsync(CancellationToken.None);

        Assert.AreEqual(0, made);
        Assert.AreEqual(1, await SearchesForAsync(scenario.Rig, scenario.Request.Id));
    }

    [TestMethod]
    public async Task AskingAgainStartsANewCycleAndEarlierAnswersNoLongerCount()
    {
        await using var scenario = await TimingScenario.CreateAsync();
        var rig = scenario.Rig;
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        await scenario.AssertSearchedNowAsync();

        await rig.CancelAsync(scenario.Request);
        (await rig.Harness.Admin.PostAsJsonAsync($"/api/v1/requests/{scenario.Request.Id}/transitions",
            new ChangeBookRequestStatusRequest("PendingAcquisition", null))).EnsureSuccessStatusCode();

        await scenario.NothingYetAsync("The normal source has not answered since the book was asked for again.");

        await rig.RecheckEverythingAsync();
        await scenario.AssertSearchedNowAsync();
        Assert.AreEqual(2, await SearchesForAsync(rig, scenario.Request.Id));
    }

    [TestMethod]
    public async Task BrowsingAndAnAdministratorsLookupNeverAskForSupervisedCopies()
    {
        await using var scenario = await TimingScenario.CreateAsync(graceMinutes: 0);
        var harness = scenario.Rig.Harness;
        await scenario.RequestAsync();
        var workId = await harness.ReadAsync(database => database.BookRequests.Select(request => request.WorkId).SingleAsync());
        var formatId = scenario.Request.Formats.Single().FormatId;

        (await harness.Admin.GetAsync($"/api/v1/catalog/works/{workId}/fulfillment-options")).EnsureSuccessStatusCode();
        var browsed = harness.Client.SearchCount;
        (await harness.Admin.GetAsync(
                $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{formatId}/providers/waiting-source/debug-search"))
            .EnsureSuccessStatusCode();
        var looked = harness.Client.SearchCount;
        // The search badges on a catalogue page.
        (await harness.Admin.PostAsJsonAsync("/api/v1/catalog/availability",
            new FamilyLibrarian.Contracts.Catalog.CandidateAvailabilityRequest("A Title Nobody Looked For", ["Some Other Author"], [])))
            .EnsureSuccessStatusCode();

        Assert.IsGreaterThan(0, browsed, "Browsing did search.");
        Assert.IsGreaterThan(browsed, looked, "The lookup did search.");
        Assert.IsGreaterThan(looked, harness.Client.SearchCount, "The search badges did search.");
        Assert.IsFalse(harness.Client.Searches.Any(search => search.Fallback));
        Assert.AreEqual(0, await SearchesForAsync(scenario.Rig, scenario.Request.Id));
    }

    private static Task<int> SearchesForAsync(WorkflowRig rig, Guid requestId) =>
        rig.Harness.ReadAsync(database => database.SupervisedSearches.CountAsync(search => search.RequestId == requestId));
}

/// <summary>Sources that confidently disagree leave a review with nothing stored to choose from; it is left as it is.</summary>
[TestClass]
public sealed class SupervisedSearchDisagreeingSourcesEndpointTests
{
    [TestMethod]
    [DataRow(0, DisplayName = "no grace period")]
    [DataRow(60, DisplayName = "the usual grace period, once it has passed")]
    public async Task AReviewForDisagreeingSourcesDoesNotHoldTheSearchAndIsNotResolvedByIt(int graceMinutes)
    {
        var first = new TimingBuiltInSource { Offers = true };
        var second = new TimingBuiltInSource { Offers = true, Id = "second-built-in" };
        await using var scenario = await TimingScenario.CreateAsync(first, graceMinutes, second);
        var rig = scenario.Rig;
        await scenario.RemoveFromNormalScheduleAsync();
        await scenario.RequestAsync();
        await scenario.BuiltInPassAsync();
        var before = await rig.Harness.ReadAsync(async database =>
        {
            var request = await database.BookRequests.Include(item => item.StatusHistory).SingleAsync();
            return (request.Status, request.ReviewCategory, request.StatusHistory.Count,
                await database.RequestReviewCandidates.CountAsync());
        });
        Assert.AreEqual((RequestStatus.NeedsReview, (RequestReviewCategory?)RequestReviewCategory.ProviderDisagreement, 2, 0), before);
        if (graceMinutes > 0)
        {
            await scenario.NothingYetAsync("Both sources have answered, but a person has not yet chosen between them.");
            await SupervisedSetup.AgeRequestsAsync(rig.Harness, TimeSpan.FromMinutes(61));
        }

        await scenario.AssertSearchedNowAsync();

        var after = await rig.Harness.ReadAsync(async database =>
        {
            var request = await database.BookRequests.Include(item => item.StatusHistory).SingleAsync();
            return (request.Status, request.ReviewCategory, request.StatusHistory.Count,
                await database.RequestReviewCandidates.CountAsync());
        });
        Assert.AreEqual(before, after, "The review is exactly as it was: nothing dismissed or resolved.");
    }
}

/// <summary>
/// A built-in source's copy that is held because it is not the requested book is recorded as acquired (a known,
/// separately tracked defect; a damaged file is correctly recorded as a failure). Neither may fulfil the request, hold
/// a supervised search back, or get in the way of an approval.
/// </summary>
[TestClass]
public sealed class BuiltInFailedCopyEndpointTests
{
    [TestMethod]
    [DataRow(true, DisplayName = "a wrong book")]
    [DataRow(false, DisplayName = "a damaged file")]
    public async Task ACopyThatFailedItsChecksFulfilsNothingBlocksNothingAndLeavesApprovalAlone(bool wrongBook)
    {
        var builtIn = new TimingBuiltInSource
        {
            Offers = true,
            Deliver = wrongBook
                ? () => EpubTestFixture.BuildMinimalEpubBytes("The Silmarillion")
                : () => Encoding.UTF8.GetBytes("This is not a book file.")
        };
        await using var scenario = await TimingScenario.CreateAsync(builtIn);
        var rig = scenario.Rig;
        await scenario.RemoveFromNormalScheduleAsync();
        await scenario.RequestAsync();

        await scenario.BuiltInPassAsync();

        // The defect for a wrong book, recorded so that a fix has to change this test; a damaged file is a plain failure.
        var attempts = await rig.Harness.ReadAsync(database => database.ProviderAttempts.AsNoTracking()
            .Where(attempt => attempt.ProviderId == "scripted-built-in").Select(attempt => attempt.Outcome).ToListAsync());
        CollectionAssert.Contains(attempts, wrongBook ? ProviderAttemptOutcome.Acquired : ProviderAttemptOutcome.Failed);
        if (!wrongBook) CollectionAssert.DoesNotContain(attempts, ProviderAttemptOutcome.Acquired);
        // It fulfils nothing.
        var state = await rig.Harness.ReadAsync(async database => (
            (await database.BookRequests.SingleAsync()).Status,
            (await database.RequestFormats.SingleAsync()).Status,
            await database.MediaAssets.CountAsync(asset =>
                asset.StorageState != MediaAssetStorageState.Unmatched && asset.StorageState != MediaAssetStorageState.Rejected &&
                asset.StorageState != MediaAssetStorageState.Destroyed)));
        Assert.AreEqual(wrongBook ? RequestStatus.PendingAcquisition : RequestStatus.NeedsReview, state.Item1);
        Assert.AreEqual(RequestFormatStatus.Requested, state.Item2);
        Assert.AreEqual(0, state.Item3, "No usable copy exists.");
        // It does not hold a supervised search back.
        await scenario.AssertSearchedNowAsync();

        // Nor an approval: the supervised copy can be requested, approved, and then holds the built-in source off.
        var formatId = scenario.Request.Formats.Single().FormatId;
        var requested = await rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{formatId}/direct-acquisitions/waiting-source/approval-1" +
            "?supervisedSearch=true&confirmLowConfidenceMatch=true", null);
        Assert.AreEqual(HttpStatusCode.Accepted, requested.StatusCode, await requested.Content.ReadAsStringAsync());
        rig.Harness.Client.StatusOverride = jobId => new ExternalProviderJobStatus(
            jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
            new ProviderInteraction("external-action", "Waiting.", null, true, null), null, null, 0,
            new ProviderAuthorization(ProviderAuthorizationState.Active, ExpiresAtUtc: DateTimeOffset.UtcNow.AddHours(1)));
        await rig.Harness.PollAsync();
        var fetched = builtIn.Fetches;
        await SupervisedSetup.AgeRequestsAsync(rig.Harness, TimeSpan.FromDays(2));
        await rig.Harness.ReadAsync(database => database.ProviderAttempts.ExecuteDeleteAsync());

        await scenario.BuiltInPassAsync();

        Assert.AreEqual(fetched, builtIn.Fetches, "The approved copy holds the built-in source off.");
    }
}

/// <summary>A built-in source a test can make empty, unready, failing, or one that delivers a chosen file.</summary>
internal sealed class TimingBuiltInSource : IAutomaticDirectAcquisitionProvider
{
    public bool Ready { get; set; } = true;

    public bool SearchFails { get; set; }

    /// <summary>Whether it has one copy of the requested book.</summary>
    public bool Offers { get; set; }

    /// <summary>What fetching that copy returns; null makes the download fail.</summary>
    public Func<byte[]>? Deliver { get; set; }

    public int Searches { get; private set; }

    public int Fetches { get; private set; }

    public string Id { get; init; } = "scripted-built-in";

    public Task<bool> IsReadyAsync(CancellationToken cancellationToken) => Task.FromResult(Ready);

    public Task<IReadOnlyList<FulfillmentOption>> FindDirectAcquisitionsAsync(
        Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken)
    {
        Searches++;
        if (SearchFails) return Task.FromException<IReadOnlyList<FulfillmentOption>>(new HttpRequestException("down"));
        IReadOnlyList<FulfillmentOption> options = Offers && mediaType == RequestMediaType.Ebook
            ?
            [
                new FulfillmentOption(Id, "built-in-copy", workId, null, mediaType, OptionKind.DirectAcquisition,
                    AcquisitionMethod.DirectDownload, "epub", "en", null, null, 0m, null, "Public domain", null, null,
                    "https://example.test/book.epub")
            ]
            : [];
        return Task.FromResult(options);
    }

    public Task<IReadOnlyList<FulfillmentOption>> FindDirectAcquisitionsAsync(
        BookIdentity identity, RequestMediaType mediaType, CancellationToken cancellationToken) =>
        FindDirectAcquisitionsAsync(Guid.Empty, mediaType, cancellationToken);

    public Task<IReadOnlyList<DirectAcquisitionFile>> FetchAsync(
        FulfillmentOption fulfillmentOption, CancellationToken cancellationToken)
    {
        Fetches++;
        return Deliver is { } deliver
            ? Task.FromResult<IReadOnlyList<DirectAcquisitionFile>>(
                [new DirectAcquisitionFile(new MemoryStream(deliver()), "the-hobbit.epub")])
            : Task.FromException<IReadOnlyList<DirectAcquisitionFile>>(new InvalidOperationException("The download failed."));
    }
}

/// <summary>One request against one external source that also offers supervised copies, with the default grace period.</summary>
internal sealed class TimingScenario : IAsyncDisposable
{
    private BookRequestResponse? _request;

    private TimingScenario(WorkflowRig rig) => Rig = rig;

    public WorkflowRig Rig { get; }

    public BookRequestResponse Request => _request ?? throw new InvalidOperationException("Nothing has been requested.");

    public static async Task<TimingScenario> CreateAsync(
        TimingBuiltInSource? builtIn = null, int graceMinutes = 60, TimingBuiltInSource? secondBuiltIn = null)
    {
        var rig = await WorkflowRig.CreateAsync(services =>
        {
            foreach (var source in new[] { builtIn, secondBuiltIn }.OfType<TimingBuiltInSource>())
            {
                services.AddSingleton<IDirectAcquisitionProvider>(source);
                services.AddSingleton<IAutomaticDirectAcquisitionProvider>(source);
            }
        });
        await SupervisedSetup.EnableAsync(rig.Harness, graceMinutes);
        var scenario = new TimingScenario(rig);
        scenario.Normal(_ => []);
        return scenario;
    }

    /// <summary>What an ordinary search returns. A supervised search always finds one copy that needs approval.</summary>
    public void Normal(Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> ordinary) =>
        Rig.Harness.Client.Script = search =>
            search.Fallback ? SupervisedSetup.OnlyWhenAskedForSupervisedCopies(search) : ordinary(search);

    public void NormalCopies(params string[] references) =>
        Normal(search => [.. references.Select(reference => WaitingRecheckClient.Identifier(reference, search))]);

    public async Task RequestAsync() => _request = await Rig.NewRequestAsync();

    public async Task SetScheduleAsync(string schedule)
    {
        var provider = await SupervisedSetup.ProviderAsync(Rig.Harness);
        (await Rig.Harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/recheck-schedule",
            new SetExternalProviderRecheckScheduleRequest(schedule))).EnsureSuccessStatusCode();
    }

    /// <summary>A source searched only when asked is not a normal source for the background passes.</summary>
    public Task RemoveFromNormalScheduleAsync() => SetScheduleAsync("Manual");

    public async Task LimitAttemptsAsync(int limit)
    {
        var provider = await SupervisedSetup.ProviderAsync(Rig.Harness);
        (await Rig.Harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/automatic-attempt-limit",
            new SetExternalProviderAutomaticAttemptLimitRequest(limit))).EnsureSuccessStatusCode();
    }

    /// <summary>The scheduled search starts a download and the source reports that it failed.</summary>
    public async Task FailTheDownloadAsync()
    {
        Rig.Harness.Client.KeepJobsRunning = true;
        await Rig.Harness.RecheckAsync();
        Assert.HasCount(1, Rig.Harness.Client.SubmittedCandidates);
        Rig.Harness.Client.KeepJobsRunning = false;
        Rig.Harness.Client.FailingReferences.UnionWith(Rig.Harness.Client.SubmittedCandidates);
        await Rig.Harness.PollAsync();
    }

    public async Task BuiltInPassAsync()
    {
        await using var scope = Rig.Harness.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AutomaticRequestFulfillmentService>()
            .ProcessPendingAsync(CancellationToken.None);
    }

    public async Task NothingYetAsync(string because)
    {
        var flagged = Rig.Harness.Client.Searches.Count(search => search.Fallback);

        Assert.AreEqual(0, await SupervisedSetup.PassAsync(Rig.Harness), because);

        Assert.AreEqual(flagged, Rig.Harness.Client.Searches.Count(search => search.Fallback), because);
    }

    /// <summary>The next pass makes exactly one supervised search, and it downloads nothing.</summary>
    public async Task AssertSearchedNowAsync()
    {
        var flagged = Rig.Harness.Client.Searches.Count(search => search.Fallback);
        var submitted = Rig.Harness.Client.SubmittedCandidates.Count;

        Assert.AreEqual(1, await SupervisedSetup.PassAsync(Rig.Harness));

        Assert.AreEqual(flagged + 1, Rig.Harness.Client.Searches.Count(search => search.Fallback));
        Assert.HasCount(submitted, Rig.Harness.Client.SubmittedCandidates, "Finding a copy downloads nothing.");
    }

    public ValueTask DisposeAsync() => Rig.DisposeAsync();
}
