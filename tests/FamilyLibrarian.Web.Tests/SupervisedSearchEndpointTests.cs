using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Web.Tests;

// One class per scenario, each with its own database: a supervised pass looks at every open request.

/// <summary>When the automatic supervised search runs, what it sends, and what it leaves behind.</summary>
[TestClass]
public sealed class SupervisedSearchWaitEndpointTests
{
    [TestMethod]
    public async Task OneFlaggedSearchStoresCopiesForTheAdministratorAtOnceAndIsNotRepeated()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var supervised = await SupervisedSetup.EnableAsync(harness, graceMinutes: 60);
        harness.Client.Script = SupervisedSetup.OnlyWhenAskedForSupervisedCopies;
        var request = await harness.RequestHobbitAsync();
        var formatId = request.Formats.Single().FormatId;

        // At the very next pass, with a normal source that has not answered yet and no wait of any kind.
        Assert.AreEqual(1, await SupervisedSetup.PassAsync(harness));

        var sent = harness.Client.Searches.Single();
        Assert.IsTrue(sent.Fallback);
        Assert.IsFalse(sent.AdministratorInitiated);
        Assert.IsEmpty(harness.Client.SubmittedCandidates, "finding a copy downloads nothing");
        var state = await harness.ReadAsync(async database => (
            (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status,
            await database.RequestReviewCandidates.CountAsync(item => item.RequestId == request.Id),
            await database.ProviderAttempts.CountAsync(item => item.RequestId == request.Id),
            await database.NotificationEvents.CountAsync(item => item.SubjectId == request.Id.ToString())));
        Assert.AreEqual(RequestStatus.PendingAcquisition, state.Status);
        Assert.AreEqual(0, state.Item2, "the requester's review queue is not involved");
        Assert.AreEqual(0, state.Item3, "the normal source's ledger is not disturbed");
        Assert.IsGreaterThan(0, state.Item4, "administrators are told");
        var told = (await harness.ReadAsync(database => database.NotificationEvents.AsNoTracking()
            .Where(item => item.SubjectId == request.Id.ToString()).ToListAsync())).Single();
        Assert.AreEqual(NotificationAudience.AdminBroadcast, told.Audience, "Administrators only.");
        Assert.IsNull(told.RecipientUserId, "No requester is told anything about it.");
        Assert.AreEqual(NotificationCategories.RequestNeedsReview, told.Category, "The existing kind of attention.");
        Assert.AreEqual("book_request", told.SubjectType, "So it opens the request page.");
        StringAssert.Contains(told.Title, "a copy needs your approval");
        StringAssert.Contains(told.Detail, "needs your approval");
        StringAssert.Contains(told.Detail, "current download status");

        var overview = await SupervisedSetup.OverviewAsync(harness, request.Id);
        var candidate = overview.Formats.Single().Sources.Single().Candidates.Single();
        Assert.AreEqual("approval-1", candidate.ProviderResultId);
        Assert.IsTrue(candidate.RequiresApproval);
        Assert.AreEqual("Incurred", candidate.CostState);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 30, 14, 5, 0, TimeSpan.Zero), candidate.CostObservedAtUtc);

        // Completed: not repeated, however many passes follow.
        Assert.AreEqual(0, await SupervisedSetup.PassAsync(harness));
        Assert.AreEqual(1, harness.Client.SearchCount);
        Assert.AreEqual(supervised, overview.Formats.Single().Sources.Single().ProviderId);
        Assert.AreEqual(formatId, overview.Formats.Single().RequestFormatId);

        // The normal scheduled recheck of the same source never carries the flag and never takes the copy.
        await harness.RecheckAsync();
        Assert.IsTrue(harness.Client.Searches.Skip(1).Any());
        Assert.IsFalse(harness.Client.Searches.Skip(1).Any(search => search.Fallback));
        Assert.IsEmpty(harness.Client.SubmittedCandidates);
    }
}

/// <summary>A request is searched at once, whatever state the normal sources are in.</summary>
[TestClass]
public sealed class SupervisedSearchProofEndpointTests
{
    /// <summary>
    /// A stored search keeps each copy's availability and the source's reason, so a blocked copy can be shown, collapsed,
    /// after the original response is gone. Nothing needed a new column: they travel with the stored candidates.
    /// </summary>
    [TestMethod]
    public async Task AStoredSearchKeepsEachCopysAvailabilityAndReasonAndReadsOlderRecordsAsUnknown()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await SupervisedSetup.EnableAsync(harness, graceMinutes: 60);
        harness.Client.Script = search => search.Fallback
            ?
            [
                WaitingRecheckClient.Identifier("blocked-1", search) with
                {
                    Acquisition = new ProviderCandidateAcquisition(
                        true, ProviderCandidateAvailability.Blocked, "Excluded by this source's policy.")
                },
                WaitingRecheckClient.Identifier("conditional-1", search) with
                {
                    Acquisition = new ProviderCandidateAcquisition(
                        true, ProviderCandidateAvailability.Conditional, "Needs approval.")
                }
            ]
            : [];
        var request = await harness.RequestHobbitAsync();
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(61));
        Assert.AreEqual(1, await SupervisedSetup.PassAsync(harness));

        var stored = (await SupervisedSetup.OverviewAsync(harness, request.Id)).Formats.Single().Sources.Single();
        var blocked = stored.Candidates.Single(candidate => candidate.ProviderResultId == "blocked-1");
        var conditional = stored.Candidates.Single(candidate => candidate.ProviderResultId == "conditional-1");
        Assert.AreEqual("Blocked", blocked.Availability);
        Assert.AreEqual("Excluded by this source's policy.", blocked.Reason);
        Assert.AreEqual("Conditional", conditional.Availability);
        Assert.IsNotNull(stored.SearchedAtUtc, "The observation time is when the search was made.");

        // A record written before availability was kept has no such fields: it reads as not blocked, never as an error.
        await harness.ReadAsync(database => database.SupervisedSearches.ExecuteUpdateAsync(set => set.SetProperty(
            search => search.CandidatesJson,
            """[{"providerResultId":"legacy-1","title":"The Hobbit","requiresApproval":true}]""")));
        var legacy = (await SupervisedSetup.OverviewAsync(harness, request.Id)).Formats.Single().Sources.Single()
            .Candidates.Single();
        Assert.AreEqual("legacy-1", legacy.ProviderResultId);
        Assert.AreEqual("Unknown", legacy.Availability, "An older record is unknown, never blocked or allowed by guess.");
        Assert.IsNull(legacy.Reason);
        Assert.IsEmpty(harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task AFormatAwaitingASourceIsSearchedAtOnce()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await SupervisedSetup.EnableAsync(harness, graceMinutes: 10_080);
        harness.Client.Script = SupervisedSetup.OnlyWhenAskedForSupervisedCopies;
        var request = await harness.RequestHobbitAsync();

        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.AppDbContext>();
            var tracked = await database.BookRequests.Include(item => item.Formats).SingleAsync(item => item.Id == request.Id);
            tracked.Formats.Single().MarkAwaitingSource(DateTimeOffset.UtcNow);
            await database.SaveChangesAsync();
        }

        Assert.AreEqual(1, await SupervisedSetup.PassAsync(harness));
        Assert.IsTrue(harness.Client.Searches.Single().Fallback);
    }
}

/// <summary>A copy waiting for a person's decision does not hold the restricted search back.</summary>
[TestClass]
public sealed class SupervisedSearchReviewBlocksEndpointTests
{
    [TestMethod]
    public async Task AnOpenCandidateReviewDoesNotBlockTheAutomaticSearch()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await SupervisedSetup.EnableAsync(harness, graceMinutes: 5);
        harness.Client.Script = _ => [WaitingRecheckClient.Collection("coll-1")];
        var request = await harness.RequestHobbitAsync();
        await harness.RecheckAsync();
        Assert.AreEqual(1, await harness.ReadAsync(database =>
            database.RequestReviewCandidates.CountAsync(item => item.RequestId == request.Id)));
        var searches = harness.Client.SearchCount;

        Assert.AreEqual(1, await SupervisedSetup.PassAsync(harness));
        Assert.AreEqual(searches + 1, harness.Client.SearchCount);
        Assert.IsTrue(harness.Client.Searches.Last().Fallback);
        Assert.AreEqual(1, await harness.ReadAsync(database =>
            database.RequestReviewCandidates.CountAsync(item => item.RequestId == request.Id)),
            "The copy a person can still choose is left alone.");
    }
}

/// <summary>A search that fails is retried three times, then waits for an administrator.</summary>
[TestClass]
public sealed class SupervisedSearchRetryEndpointTests
{
    [TestMethod]
    public async Task AFailingSearchIsTriedFourTimesInAll()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await SupervisedSetup.EnableAsync(harness, graceMinutes: 5);
        harness.Client.Script = _ => throw new HttpRequestException("down");
        var request = await harness.RequestHobbitAsync();
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromMinutes(6));

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            await SupervisedSetup.PassAsync(harness);
            // Not due again until its delay has passed.
            await SupervisedSetup.PassAsync(harness);
            Assert.AreEqual(Math.Min(attempt, 4), harness.Client.SearchCount, $"after pass {attempt}");
            await harness.ReadAsync(database => database.SupervisedSearches
                .Where(search => search.NextAttemptAtUtc != null)
                .ExecuteUpdateAsync(set => set.SetProperty(
                    search => search.NextAttemptAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1))));
        }

        var source = (await SupervisedSetup.OverviewAsync(harness, request.Id)).Formats.Single().Sources.Single();
        Assert.IsNull(source.SearchedAtUtc);
        Assert.IsNull(source.NextAttemptAtUtc);
        Assert.AreEqual("The source could not be searched.", source.Error);
    }
}

/// <summary>The administrator's own search and request, and who may not use them.</summary>
[TestClass]
public sealed class SupervisedSearchAdministratorEndpointTests
{
    [TestMethod]
    public async Task AnAdministratorSearchesWithoutWaitingAndRequestsACopyByThatSameSearch()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var providerId = await SupervisedSetup.EnableAsync(harness, graceMinutes: 10_080);
        harness.Client.Script = SupervisedSetup.OnlyWhenAskedForSupervisedCopies;
        var request = await harness.RequestHobbitAsync();
        var formatId = request.Formats.Single().FormatId;
        var searchPath = $"/api/v1/admin/requests/{request.Id}/formats/{formatId}/supervised-searches";

        using (var member = harness.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }))
        {
            var login = await member.PostAsJsonAsync("/api/auth/login",
                new LoginRequest { Email = WebTestFixture.UserEmail, Password = WebTestFixture.UserPassword });
            Assert.AreEqual(HttpStatusCode.NoContent, login.StatusCode);
            member.DefaultRequestHeaders.Add(
                AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(member));
            Assert.AreEqual(HttpStatusCode.Forbidden,
                (await member.GetAsync($"/api/v1/admin/requests/{request.Id}/supervised-searches")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await member.PostAsync(searchPath, null)).StatusCode);
        }

        Assert.AreEqual(0, harness.Client.SearchCount);

        var searched = await harness.Admin.PostAsync(searchPath, null);
        searched.EnsureSuccessStatusCode();
        Assert.IsTrue(harness.Client.Searches.Single().Fallback);
        Assert.IsTrue(harness.Client.Searches.Single().AdministratorInitiated);

        var acquire = $"/api/v1/admin/requests/{request.Id}/formats/{formatId}/direct-acquisitions/{providerId}/approval-1" +
            "?supervisedSearch=true&confirmLowConfidenceMatch=true";
        var requested = await harness.Admin.PostAsync(acquire, null);

        Assert.AreEqual(HttpStatusCode.Accepted, requested.StatusCode, await requested.Content.ReadAsStringAsync());
        CollectionAssert.AreEqual(new List<string> { "approval-1" }, harness.Client.SubmittedCandidates);
        var recheck = harness.Client.Searches.Skip(1).ToArray();
        Assert.HasCount(1, recheck, "only the search that found it is repeated");
        Assert.IsTrue(recheck[0].Fallback && recheck[0].AdministratorInitiated);
        Assert.IsFalse(await harness.ReadAsync(database =>
            database.ProviderAcquisitionJobs.Select(job => job.IsAutomaticAcquisition).SingleAsync()));
    }
}

/// <summary>The setting itself.</summary>
[TestClass]
public sealed class SupervisedSearchSettingEndpointTests
{
    [TestMethod]
    public async Task ItCanBeTurnedOnOnlyForASourceThatOffersItAndNothingIsSearchedWhileItIsOff()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var provider = await SupervisedSetup.ProviderAsync(harness);
        var path = $"/api/v1/admin/external-providers/{provider.Id}/fallback-search";
        Assert.IsFalse(provider.SupportsFallbackSearch);
        Assert.IsFalse(provider.FallbackSearchEnabled);

        var refused = await harness.Admin.PutAsJsonAsync(path, new SetExternalProviderFallbackSearchRequest(true, 60));
        Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);
        var badWait = await harness.Admin.PutAsJsonAsync(path, new SetExternalProviderFallbackSearchRequest(false, -1));
        Assert.AreEqual(HttpStatusCode.BadRequest, badWait.StatusCode);

        // Declared but not turned on: still nothing is searched this way, even long after any wait.
        await SupervisedSetup.DeclareAsync(harness, provider.Id);
        harness.Client.Script = SupervisedSetup.OnlyWhenAskedForSupervisedCopies;
        var request = await harness.RequestHobbitAsync();
        await SupervisedSetup.AgeRequestsAsync(harness, TimeSpan.FromDays(2));
        Assert.AreEqual(0, await SupervisedSetup.PassAsync(harness));
        Assert.AreEqual(0, harness.Client.SearchCount);
        var overview = await SupervisedSetup.OverviewAsync(harness, request.Id);
        Assert.IsFalse(overview.Available);

        (await harness.Admin.PutAsJsonAsync(path, new SetExternalProviderFallbackSearchRequest(true, 90)))
            .EnsureSuccessStatusCode();
        var saved = await SupervisedSetup.ProviderAsync(harness);
        Assert.IsTrue(saved.SupportsFallbackSearch && saved.FallbackSearchEnabled);
        Assert.AreEqual(90, saved.InconclusiveSourceGraceMinutes);
    }
}

internal static class SupervisedSetup
{
    /// <summary>A copy requiring approval for a supervised search, and nothing for any other search.</summary>
    public static IReadOnlyList<ExternalProviderCandidate> OnlyWhenAskedForSupervisedCopies(
        ExternalProviderSearchRequest search) =>
        search.Fallback
            ?
            [
                WaitingRecheckClient.Identifier("approval-1", search) with
                {
                    Acquisition = new ProviderCandidateAcquisition(
                        true, ProviderCandidateAvailability.Conditional, "Needs approval.",
                        new ProviderCost(ProviderCostState.Incurred, "Counts against an allowance.", 4096,
                            new DateTimeOffset(2026, 11, 30, 14, 5, 0, TimeSpan.Zero)))
                }
            ]
            : [];

    public static async Task<ExternalProviderResponse> ProviderAsync(WaitingHarness harness) =>
        (await harness.Admin.GetFromJsonAsync<ExternalProviderResponse[]>("/api/v1/admin/external-providers/"))!.Single();

    /// <summary>Has the source declare the feature, as an administrator's Test Connection would record it.</summary>
    public static async Task DeclareAsync(WaitingHarness harness, Guid id)
    {
        harness.Client.Features = ["fallback-search", "approval-control"];
        (await harness.Admin.PostAsync($"/api/v1/admin/external-providers/{id}/test", null)).EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Turns the source's supervised search on. The "ask me when a restricted copy exists" setting is off unless a test
    /// asks for it, so the older cases keep testing what they were written for: this search, not the hold on ordinary copies.
    /// </summary>
    public static async Task<string> EnableAsync(WaitingHarness harness, int graceMinutes, bool askWhenRestricted = false)
    {
        var provider = await ProviderAsync(harness);
        await DeclareAsync(harness, provider.Id);
        (await harness.Admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
            new SetExternalProviderFallbackSearchRequest(true, graceMinutes))).EnsureSuccessStatusCode();
        await SetAskWhenRestrictedAsync(harness, askWhenRestricted);
        return provider.ProviderId;
    }

    public static async Task SetAskWhenRestrictedAsync(WaitingHarness harness, bool ask) =>
        (await harness.Admin.PutAsJsonAsync(
            "/api/v1/admin/policy/restricted-copy-choice",
            new FamilyLibrarian.Contracts.Policy.SetAskWhenRestrictedCopyExistsRequest(ask))).EnsureSuccessStatusCode();

    public static async Task<int> PassAsync(WaitingHarness harness)
    {
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SupervisedSearchService>()
            .ProcessDueAsync(CancellationToken.None);
    }

    /// <summary>Moves every request's entry into the queue into the past, as if that long had gone by.</summary>
    public static async Task AgeRequestsAsync(WaitingHarness harness, TimeSpan by)
    {
        var then = DateTimeOffset.UtcNow - by;
        await harness.ReadAsync(database => database.BookRequests.ExecuteUpdateAsync(
            set => set.SetProperty(request => request.RequestedAtUtc, then)));
        await harness.ReadAsync(database => database.Set<RequestStatusHistory>().ExecuteUpdateAsync(
            set => set.SetProperty(entry => entry.OccurredAtUtc, then)));
        await harness.ReadAsync(database => database.SupervisedSearches
            .Where(search => search.SearchedSourceEnabledAtUtc == null && search.CompletedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(search => search.CycleStartedAtUtc, then)));
        // A source switched on during the test was switched on that long ago too, or the request would wait for it afresh.
        await harness.ReadAsync(database => database.ExternalProviders.Where(provider => provider.FallbackSearchEnabledAtUtc != null)
            .ExecuteUpdateAsync(set => set.SetProperty(provider => provider.FallbackSearchEnabledAtUtc, then)));
    }

    public static async Task<SupervisedSearchResponse> OverviewAsync(WaitingHarness harness, Guid requestId) =>
        (await harness.Admin.GetFromJsonAsync<SupervisedSearchResponse>(
            $"/api/v1/admin/requests/{requestId}/supervised-searches"))!;
}
