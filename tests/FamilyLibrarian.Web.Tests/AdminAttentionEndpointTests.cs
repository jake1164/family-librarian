using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Operations;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

// One database per scenario: a supervised pass looks at every open request, so scenarios must not share one.

/// <summary>
/// Needs attention over real stored facts: what Tasks counts, what the queue filter lists, and what a requester is
/// allowed to learn. Nothing here calls a provider; the facts are the rows Family Librarian already holds.
/// </summary>
[TestClass]
public sealed class AdminAttentionEndpointTests
{
    private static ProviderCandidateAcquisition Offer(ProviderCandidateAvailability availability, string reason) =>
        new(true, availability, reason, new ProviderCost(ProviderCostState.Incurred, "Counts against an allowance.", 4096));

    private static async Task<AdminTasksResponse> TasksAsync(WaitingHarness harness) =>
        (await harness.Admin.GetFromJsonAsync<AdminTasksResponse>("/api/v1/admin/tasks/"))!;

    // A test database never downloads the built-in catalogue, which is a source issue of its own.
    private static async Task<DegradedSystemComponentResponse[]> OtherSourceIssuesAsync(WaitingHarness harness) =>
        (await TasksAsync(harness)).SourceIssues!.Where(issue => issue.Name != "Project Gutenberg catalogue").ToArray();

    private static async Task<AdminRequestAttentionResponse> AttentionAsync(WaitingHarness harness) =>
        (await harness.Admin.GetFromJsonAsync<AdminRequestAttentionResponse>("/api/v1/admin/requests/attention"))!;

    private static async Task<AdminBookRequestResponse[]> QueueAsync(WaitingHarness harness, string query) =>
        (await harness.Admin.GetFromJsonAsync<AdminBookRequestListResponse>($"/api/v1/admin/requests/{query}"))!.Requests.ToArray();

    /// <summary>The request as its own requester reads it: the same read model, through the requester's route.</summary>
    private static async Task<BookRequestResponse> RequesterViewAsync(WaitingHarness harness, Guid requestId)
    {
        var mine = (await harness.Admin.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests"))!;
        return mine.Active.Concat(mine.History).Single(item => item.Id == requestId);
    }

    private static async Task<BookRequestResponse> RequestAsync(WaitingHarness harness, params string[] formats)
    {
        var resolve = await harness.Admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        var created = await harness.Admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(work!.Id, formats, null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<BookRequestResponse>())!;
    }

    private static async Task StartSupervisedSearchAsync(WaitingHarness harness, Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> script)
    {
        await SupervisedSetup.EnableAsync(harness, graceMinutes: 60);
        harness.Client.Script = script;
    }

    [TestMethod]
    public async Task SeveralCopiesFoundForOneFormatAreOneApprovalAndOneListedRequest()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await StartSupervisedSearchAsync(harness, search => search.Fallback
            ?
            [
                WaitingRecheckClient.Identifier("copy-1", search) with { Acquisition = Offer(ProviderCandidateAvailability.Conditional, "Needs approval.") },
                WaitingRecheckClient.Identifier("copy-2", search) with { Acquisition = Offer(ProviderCandidateAvailability.Available, "Needs approval.") },
                WaitingRecheckClient.Identifier("copy-3", search) with { Acquisition = Offer(ProviderCandidateAvailability.Blocked, "Excluded by this source's policy.") }
            ]
            : []);
        var request = await RequestAsync(harness, "Ebook");
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(61));
        Assert.AreEqual(1, await SupervisedSetup.PassAsync(harness));

        var tasks = await TasksAsync(harness);
        Assert.AreEqual(1, tasks.Summary.NeedsAttention.Total, "Two approvable copies are still one format.");
        Assert.AreEqual(1, tasks.Summary.NeedsAttention.Approval);
        Assert.AreEqual(0, tasks.Summary.NeedsAttention.MatchReview + tasks.Summary.NeedsAttention.PublishingFailure +
            tasks.Summary.NeedsAttention.ReadinessAction);
        var format = tasks.Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single();
        Assert.AreEqual("AwaitingApproval", format.ProgressCode);
        Assert.AreEqual("Administrator", format.Attention!.State);
        Assert.AreEqual("Approval", format.Attention.Reason);
        Assert.AreEqual(2, format.Attention.ActionableCandidateCount);
        Assert.AreEqual(1, format.Attention.BlockedCandidateCount);
        CollectionAssert.Contains(format.Attention.SourceNames.ToList(), "Waiting Source");
        Assert.AreEqual("Needs approval", format.ProgressDescription);

        // The attention summary, the filtered list and the Tasks count agree.
        Assert.AreEqual(1, (await AttentionAsync(harness)).NeedsAttention.Total);
        Assert.AreEqual(request.Id, (await QueueAsync(harness, "?attention=Approval")).Single().Request.Id);
        Assert.AreEqual(request.Id, (await QueueAsync(harness, "?attention=any")).Single().Request.Id);
        Assert.IsEmpty(await QueueAsync(harness, "?attention=PublishingFailure"));
        Assert.AreEqual(
            HttpStatusCode.BadRequest, (await harness.Admin.GetAsync("/api/v1/admin/requests/?attention=NotAReason")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await harness.Admin.GetAsync("/api/v1/admin/requests/?attention=None")).StatusCode);
        Assert.IsEmpty(harness.Client.SubmittedCandidates, "Counting an approval downloads nothing.");
    }

    [TestMethod]
    public async Task ASourceIsReportedForItsOwnProblemOnlyAndNotOnceItIsSwitchedOff()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var request = await harness.RequestHobbitAsync();
        var format = request.Formats.Single().FormatId;
        var providerId = (await harness.ReadAsync(database => database.ExternalProviders.AsNoTracking().SingleAsync())).ProviderId;

        async Task RecordAsync(ProviderAttemptOutcome outcome) => await harness.ReadAsync(async database =>
        {
            database.ProviderAttempts.Add(new ProviderAttempt(
                request.Id, format, providerId, outcome, "Recorded.", DateTimeOffset.UtcNow.AddMinutes(1), null));
            return await database.SaveChangesAsync();
        });

        // One book whose copy did not work out says nothing about the source.
        await RecordAsync(ProviderAttemptOutcome.Failed);
        Assert.IsEmpty(await OtherSourceIssuesAsync(harness));
        Assert.IsEmpty((await AttentionAsync(harness)).ProviderIssues);

        await RecordAsync(ProviderAttemptOutcome.Blocked);
        var tasks = await TasksAsync(harness);
        Assert.HasCount(tasks.Summary.SourceAttention, tasks.SourceIssues!);
        Assert.HasCount(1, await OtherSourceIssuesAsync(harness));
        Assert.HasCount(1, (await AttentionAsync(harness)).ProviderIssues);

        await harness.ReadAsync(async database =>
        {
            (await database.ExternalProviders.SingleAsync()).SetEnabled(false, null, DateTimeOffset.UtcNow);
            return await database.SaveChangesAsync();
        });
        Assert.IsEmpty(await OtherSourceIssuesAsync(harness));
        Assert.IsEmpty((await AttentionAsync(harness)).ProviderIssues);

        // Switched through the administrator's own endpoint: old results go.
        var id = (await harness.ReadAsync(database => database.ExternalProviders.AsNoTracking().SingleAsync())).Id;
        foreach (var enabled in new[] { true, false })
        {
            (await harness.Admin.PutAsJsonAsync(
                $"/api/v1/admin/external-providers/{id}/enabled", new SetExternalProviderEnabledRequest(enabled)))
                .EnsureSuccessStatusCode();
        }

        var stored = await harness.ReadAsync(database => database.ExternalProviders.AsNoTracking().SingleAsync());
        Assert.IsNull(stored.LastTestedAtUtc);
        Assert.IsNull(stored.CachedHealthStatus);
        // A source can still be tested before it is switched on; the screen is what leaves the button off.
        (await harness.Admin.PostAsync($"/api/v1/admin/external-providers/{id}/test", null)).EnsureSuccessStatusCode();
        Assert.IsEmpty(await OtherSourceIssuesAsync(harness));
    }

    [TestMethod]
    public async Task TheRequesterNeverSeesApprovalPolicyOrSourceFactsAndOnlyAnAdministratorGetsTheEndpoints()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await StartSupervisedSearchAsync(harness, search => search.Fallback
            ?
            [
                WaitingRecheckClient.Identifier("copy-1", search) with { Acquisition = Offer(ProviderCandidateAvailability.Conditional, "Counts 4 KB of allowance.") },
                WaitingRecheckClient.Identifier("copy-2", search) with { Acquisition = Offer(ProviderCandidateAvailability.Blocked, "Ratio below the source's limit.") }
            ]
            : []);
        var request = await RequestAsync(harness, "Ebook");
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(61));
        await SupervisedSetup.PassAsync(harness);

        var requester = await RequesterViewAsync(harness, request.Id);
        var format = requester.Formats.Single();
        Assert.IsNull(format.Attention, "Attention detail is the administrator's own view.");
        Assert.AreEqual("LibrarianReviewing", format.ProgressCode);
        var text = format.ProgressCode + format.ProgressDescription + requester.StatusDescription;
        foreach (var secret in new[] { "allowance", "Ratio", "policy", "Waiting Source", "approval", "Blocked" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        var mine = await harness.Admin.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests");
        Assert.IsTrue(mine!.Active.SelectMany(item => item.Formats).All(item => item.Attention is null));

        using var reader = await fixture.CreateUserClientAsync();
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/admin/requests/attention")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/admin/requests/?attention=any")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/admin/tasks/")).StatusCode);
    }

    [TestMethod]
    public async Task OnlyBlockedCopiesShowTheirReasonsButNothingToApproveAndNoFailure()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await StartSupervisedSearchAsync(harness, search => search.Fallback
            ?
            [WaitingRecheckClient.Identifier("blocked-1", search) with { Acquisition = Offer(ProviderCandidateAvailability.Blocked, "Excluded by this source's policy.") }]
            : []);
        var request = await RequestAsync(harness, "Ebook");
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(61));
        await SupervisedSetup.PassAsync(harness);

        var tasks = await TasksAsync(harness);
        Assert.AreEqual(0, tasks.Summary.NeedsAttention.Total);
        var format = tasks.Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single();
        Assert.AreEqual("PolicyBlocked", format.ProgressCode);
        Assert.AreEqual("None", format.Attention!.State);
        Assert.AreEqual(0, format.Attention.ActionableCandidateCount);
        Assert.AreEqual(1, format.Attention.BlockedCandidateCount);
        CollectionAssert.Contains(format.Attention.BlockedReasons.ToList(), "Excluded by this source's policy.");
        Assert.IsEmpty(await QueueAsync(harness, "?attention=any"));
        var requester = await RequesterViewAsync(harness, request.Id);
        Assert.AreNotEqual("PolicyBlocked", requester.Formats.Single().ProgressCode);
    }

    [TestMethod]
    public async Task OnlyTheOutstandingFormatCountsOnceTheOtherIsFulfilledByAnotherSource()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await StartSupervisedSearchAsync(harness, search => search.Fallback
            ? [WaitingRecheckClient.Identifier("copy-1", search) with { Acquisition = Offer(ProviderCandidateAvailability.Conditional, "Needs approval.") }]
            : []);
        var request = await RequestAsync(harness, "Ebook", "Audiobook");
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(61));
        Assert.AreEqual(2, await SupervisedSetup.PassAsync(harness));

        // The fake source answers only for ebooks, so give the audiobook its own stored answer from the same cycle.
        var audiobook = request.Formats.Single(item => item.MediaType == "Audiobook").FormatId;
        await harness.ReadAsync(async database =>
        {
            var answer = await database.SupervisedSearches.SingleAsync(item => item.RequestFormatId == audiobook);
            answer.Complete(
                """[{"providerResultId":"audio-1","title":"The Hobbit","requiresApproval":true,"availability":"Conditional"}]""",
                1, DateTimeOffset.UtcNow);
            await database.SaveChangesAsync();
            return 0;
        });
        Assert.AreEqual(2, (await TasksAsync(harness)).Summary.NeedsAttention.Approval, "Each format is counted separately.");

        var ebook = request.Formats.Single(item => item.MediaType == "Ebook").FormatId;
        await harness.ReadAsync(database => database.RequestFormats.Where(item => item.Id == ebook)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, RequestFormatStatus.Available)));

        var tasks = await TasksAsync(harness);
        Assert.AreEqual(1, tasks.Summary.NeedsAttention.Total, "A format another source fulfilled no longer needs a decision.");
        var formats = tasks.Requests.Single(item => item.Request.Id == request.Id).Request.Formats;
        Assert.AreEqual("Administrator", formats.Single(item => item.MediaType == "Audiobook").Attention!.State);
        Assert.AreNotEqual("Administrator", formats.Single(item => item.MediaType == "Ebook").Attention?.State);
        Assert.AreEqual(1, (await QueueAsync(harness, "?attention=Approval")).Length);
    }

    [TestMethod]
    public async Task AnApprovedCopyWaitingOnASourceIsRecordedAndNeverAskedForAgain()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await StartSupervisedSearchAsync(harness, search => search.Fallback
            ? [WaitingRecheckClient.Identifier("copy-1", search) with { Acquisition = Offer(ProviderCandidateAvailability.Conditional, "Needs approval.") }]
            : []);
        var request = await RequestAsync(harness, "Ebook");
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(61));
        await SupervisedSetup.PassAsync(harness);
        Assert.AreEqual(1, (await TasksAsync(harness)).Summary.NeedsAttention.Approval);

        var formatId = request.Formats.Single().FormatId;
        var providerId = (await SupervisedSetup.ProviderAsync(harness)).Id;
        var jobId = await SeedJobAsync(harness, request.Id, formatId, providerId, "approval", hold: null);
        Assert.AreEqual(1, (await TasksAsync(harness)).Summary.NeedsAttention.Approval, "An offer waiting for approval is approval work.");

        await UpdateJobAsync(harness, jobId, "external-action", ProviderJobFormatHold.Approved, "Waits until the source allows it.");
        var waiting = await TasksAsync(harness);
        Assert.AreEqual(0, waiting.Summary.NeedsAttention.Total, "Approval recorded: no repeated demand, and other copies are stale.");
        var format = waiting.Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single();
        Assert.AreEqual("ApprovedWaiting", format.ProgressCode);
        StringAssert.Contains(format.Attention!.AdminText, "Waits until the source allows it.");
        Assert.AreEqual("BeingArranged", (await RequesterViewAsync(harness, request.Id)).Formats.Single().ProgressCode);

        await UpdateJobAsync(harness, jobId, "approval", ProviderJobFormatHold.Unconfirmed, null);
        var uncertain = await TasksAsync(harness);
        Assert.AreEqual(0, uncertain.Summary.NeedsAttention.Total, "An uncertain submission is reconciled, not approved again.");
        Assert.AreEqual("PendingReconciliation", uncertain.Requests.Single(item => item.Request.Id == request.Id)
            .Request.Formats.Single().ProgressCode);
        Assert.IsEmpty(harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task AProviderStepOnlyAPersonCanTakeCountsAsASourceAction()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await SupervisedSetup.DeclareAsync(harness, (await SupervisedSetup.ProviderAsync(harness)).Id);
        var request = await RequestAsync(harness, "Ebook");
        var providerId = (await SupervisedSetup.ProviderAsync(harness)).Id;
        await SeedJobAsync(
            harness, request.Id, request.Formats.Single().FormatId, providerId, "human-verification", hold: null);

        var tasks = await TasksAsync(harness);
        Assert.AreEqual(1, tasks.Summary.NeedsAttention.ReadinessAction);
        Assert.AreEqual(1, tasks.Summary.NeedsAttention.Total);
        Assert.AreEqual(request.Id, (await QueueAsync(harness, "?attention=ReadinessAction")).Single().Request.Id);
        Assert.IsEmpty(await QueueAsync(harness, "?attention=Approval"));
    }

    [TestMethod]
    public async Task RoutineWaitingAndAnOpenRequesterQuestionAreNotCounted()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var waiting = await RequestAsync(harness, "Ebook");

        var tasks = await TasksAsync(harness);
        Assert.AreEqual(0, tasks.Summary.NeedsAttention.Total);
        var format = tasks.Requests.Single(item => item.Request.Id == waiting.Id).Request.Formats.Single();
        Assert.AreEqual("AwaitingNextCheck", format.ProgressCode);
        Assert.AreEqual("None", format.Attention!.State);
        Assert.AreEqual(0, (await AttentionAsync(harness)).NeedsAttention.Total);
    }

    /// <summary>Puts the request into a librarian review that holds one stored copy from the named source (replacing any earlier copy).</summary>
    private static Task<int> SeedReviewCopyAsync(WaitingHarness harness, BookRequestResponse request, string providerId) =>
        harness.ReadAsync(async database =>
        {
            var stored = await database.BookRequests.Include(item => item.Formats).SingleAsync(item => item.Id == request.Id);
            RequestReviewCandidateInput[] copies =
            [
                new RequestReviewCandidateInput(
                    request.Formats.Single().FormatId, providerId, "review-copy-1", "The Hobbit", "J. R. R. Tolkien", "en",
                    null, null, "Tolkien - The Hobbit (epub)", false)
            ];
            if (stored.Status == RequestStatus.NeedsReview)
            {
                stored.RefreshPreferenceReview("Choose between copies.", DateTimeOffset.UtcNow, copies);
            }
            else
            {
                stored.MarkNeedsReview(
                    RequestReviewCategory.PreferenceAmbiguity, "Choose between copies.", DateTimeOffset.UtcNow, copies);
            }

            await database.SaveChangesAsync();
            return 0;
        });

    /// <summary>The three views an administrator reads must agree: Tasks, the attention endpoint and the queue filters.</summary>
    private static async Task AssertAgreeAsync(
        WaitingHarness harness, Guid requestId, int approval, int matchReview, string because)
    {
        var tasks = (await TasksAsync(harness)).Summary.NeedsAttention;
        var counts = (await AttentionAsync(harness)).NeedsAttention;
        Assert.AreEqual(approval, tasks.Approval, $"Tasks approval: {because}");
        Assert.AreEqual(matchReview, tasks.MatchReview, $"Tasks review: {because}");
        Assert.AreEqual(approval + matchReview, tasks.Total, $"Tasks total: {because}");
        Assert.AreEqual(tasks, counts, $"The attention endpoint must equal Tasks: {because}");
        Assert.AreEqual(approval, (await QueueAsync(harness, "?attention=Approval")).Count(item => item.Request.Id == requestId), because);
        Assert.AreEqual(
            matchReview, (await QueueAsync(harness, "?attention=MatchReview")).Count(item => item.Request.Id == requestId), because);
        Assert.AreEqual(
            approval + matchReview > 0 ? 1 : 0, (await QueueAsync(harness, "?attention=any")).Count(item => item.Request.Id == requestId), because);
    }

    [TestMethod]
    public async Task AReviewCopyStopsBeingApprovableWhenItsExternalSourceIsRemovedButTheRequestStaysInReview()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var request = await RequestAsync(harness, "Ebook");
        await SeedReviewCopyAsync(harness, request, "waiting-source");

        await AssertAgreeAsync(harness, request.Id, approval: 1, matchReview: 0, "the source is registered and enabled");
        var before = (await TasksAsync(harness)).Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single();
        Assert.AreEqual(1, before.Attention!.ActionableCandidateCount);
        CollectionAssert.Contains(before.Attention.SourceNames.ToList(), "Waiting Source");

        var removed = await harness.Admin.DeleteAsync($"/api/v1/admin/external-providers/{(await SupervisedSetup.ProviderAsync(harness)).Id}");
        Assert.AreEqual(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.AreEqual(1, await harness.ReadAsync(database => database.RequestReviewCandidates.CountAsync()), "The stored copy is kept as history.");

        await AssertAgreeAsync(harness, request.Id, approval: 0, matchReview: 1, "the source was removed");
        var after = (await TasksAsync(harness)).Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single();
        Assert.AreEqual(0, after.Attention!.ActionableCandidateCount, "A copy nothing can fetch is not on offer.");
        Assert.AreEqual("MatchReview", after.Attention.Reason, "The request is still the administrator's to resolve.");
        Assert.IsEmpty(harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task UnknownAndMetadataOnlySourcesNeverContributeAndADisabledExternalSourceComesBack()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var unknown = await RequestAsync(harness, "Ebook");
        await SeedReviewCopyAsync(harness, unknown, "never-registered");
        await AssertAgreeAsync(harness, unknown.Id, approval: 0, matchReview: 1, "no such source exists");

        // A built-in that only supplies metadata can never fetch a file.
        await SeedReviewCopyAsync(harness, unknown, "demo");
        await AssertAgreeAsync(harness, unknown.Id, approval: 0, matchReview: 1, "a metadata-only built-in has nothing to fetch");

        await SeedReviewCopyAsync(harness, unknown, "waiting-source");
        var provider = await SupervisedSetup.ProviderAsync(harness);
        (await harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(false)))
            .EnsureSuccessStatusCode();
        await AssertAgreeAsync(harness, unknown.Id, approval: 0, matchReview: 1, "the source is disabled");
        (await harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        await AssertAgreeAsync(harness, unknown.Id, approval: 1, matchReview: 0, "the source is enabled again");
    }

    [TestMethod]
    public async Task ARegisteredBuiltInSourceStillOffersItsReviewCopyUntilAdministratorsTurnItOff()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var request = await RequestAsync(harness, "Ebook");
        await SeedReviewCopyAsync(harness, request, "gutendex");

        await AssertAgreeAsync(harness, request.Id, approval: 1, matchReview: 0, "Project Gutenberg is registered and on");
        var format = (await TasksAsync(harness)).Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single();
        Assert.AreEqual(1, format.Attention!.ActionableCandidateCount);
        CollectionAssert.Contains(format.Attention.SourceNames.ToList(), "Project Gutenberg");

        (await harness.Admin.PutAsJsonAsync("/api/v1/admin/integrations/metadata/gutendex/enabled", new SetProviderEnabledRequest(false)))
            .EnsureSuccessStatusCode();
        await AssertAgreeAsync(harness, request.Id, approval: 0, matchReview: 1, "the built-in source was turned off");
        (await harness.Admin.PutAsJsonAsync("/api/v1/admin/integrations/metadata/gutendex/enabled", new SetProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        await AssertAgreeAsync(harness, request.Id, approval: 1, matchReview: 0, "the built-in source was turned back on");
    }

    [TestMethod]
    public async Task TheAttentionFilterAcceptsOnlyTheFiveNamedValuesAnyCaseAndNothingElse()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var request = await RequestAsync(harness, "Ebook");
        await SeedReviewCopyAsync(harness, request, "waiting-source");

        // Omitted, empty and blank behave as no filter: the whole open queue, exactly as before the filter existed.
        foreach (var unfiltered in new[] { string.Empty, "?attention=", "?attention=%20" })
        {
            Assert.AreEqual(request.Id, (await QueueAsync(harness, unfiltered)).Single().Request.Id, $"'{unfiltered}'");
        }

        foreach (var named in new[] { "any", "ANY", "Any", "Approval", "approval", "APPROVAL" })
        {
            Assert.AreEqual(request.Id, (await QueueAsync(harness, $"?attention={named}")).Single().Request.Id, named);
        }

        foreach (var named in new[] { "MatchReview", "matchreview", "PUBLISHINGFAILURE", "PublishingFailure", "readinessaction", "ReadinessAction" })
        {
            Assert.IsEmpty(await QueueAsync(harness, $"?attention={named}"), named);
        }

        var rejected = new[]
        {
            "1", "0", "2", "4", "5", "-1", "99", "1.0", "0x1", "%2B1", // numbers are accepted by Enum.TryParse; they are not names
            "Approval,MatchReview", "Approval%2CMatchReview", "Approval%2C%20MatchReview", "any,Approval", "Approval%7CMatchReview", // combinations
            "None", "none", "NotAReason", "Approvals", "Approv", "%20Approval", "Approval%20", "any%20", "true", "*"
        };
        foreach (var value in rejected)
        {
            var response = await harness.Admin.GetAsync($"/api/v1/admin/requests/?attention={value}");
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, $"attention={value} must be refused");
            StringAssert.Contains(await response.Content.ReadAsStringAsync(), "attention");
        }

        // A refused value is refused alongside a status too, and the status filter still works with a valid reason.
        Assert.AreEqual(
            HttpStatusCode.BadRequest, (await harness.Admin.GetAsync("/api/v1/admin/requests/?status=NeedsReview&attention=1")).StatusCode);
        Assert.AreEqual(
            request.Id, (await QueueAsync(harness, "?status=NeedsReview&attention=Approval")).Single().Request.Id);
    }

    private static async Task<Guid> SeedJobAsync(
        WaitingHarness harness, Guid requestId, Guid formatId, Guid externalProviderId, string interaction, ProviderJobFormatHold? hold)
    {
        var now = DateTimeOffset.UtcNow;
        return await harness.ReadAsync(async database =>
        {
            var job = new ProviderAcquisitionJob(
                requestId, formatId, externalProviderId, "waiting-source", null, $"idem-{Guid.NewGuid():N}", "copy-1", null, null, now);
            job.RecordSubmission("provider-job-1", ProviderAcquisitionJobLifecycleState.Queued, null, now);
            job.ApplyStatus(
                ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-approval", interaction, "Choose how this copy may be downloaded.",
                null, null, null, null, null, null, null, now.AddMinutes(10), now);
            if (hold is { } held)
            {
                job.RecordFormatHold(held, null, now);
            }

            database.ProviderAcquisitionJobs.Add(job);
            await database.SaveChangesAsync();
            return job.Id;
        });
    }

    private static Task<int> UpdateJobAsync(
        WaitingHarness harness, Guid jobId, string interaction, ProviderJobFormatHold hold, string? message) =>
        harness.ReadAsync(async database =>
        {
            var now = DateTimeOffset.UtcNow;
            var job = await database.ProviderAcquisitionJobs.SingleAsync(item => item.Id == jobId);
            job.ApplyStatus(
                ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility", interaction, message,
                null, null, null, null, null, null, null, now.AddMinutes(10), now);
            job.RecordFormatHold(hold, null, now);
            await database.SaveChangesAsync();
            return 0;
        });
}
