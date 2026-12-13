using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Policy;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

// The "ask me when a restricted copy exists" rule. The one external source is both the ordinary source (it offers
// copy-a to an ordinary search) and the restricted one (a flagged search finds what the script says). Each case has
// its own database. "Usable" means a sure title and author match that the source does not block.

/// <summary>What an ordinary download does while a restricted source may hold a usable copy.</summary>
[TestClass]
public sealed class RestrictedCopyChoiceEndpointTests
{
    private const string Ordinary = "copy-a";

    [TestMethod]
    public async Task WhenAskingAUsableRestrictedCopyHoldsTheOrdinaryDownloadUntilTheAdministratorChooses()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var rig = scenario.Rig;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();

        // The restricted source has not answered, so the ordinary copy is not fetched yet.
        await rig.Harness.RecheckAsync();
        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates, "It waits for the restricted search.");

        await SupervisedSetup.PassAsync(rig.Harness);
        await rig.Harness.RecheckAsync();

        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates, "A usable restricted copy is waiting for the administrator.");
        var overview = await SupervisedSetup.OverviewAsync(rig.Harness, scenario.Request.Id);
        Assert.IsTrue(overview.Formats.Single().HeldForAdministrator);
        Assert.AreEqual("approval-1", overview.Formats.Single().Sources.Single().Candidates.Single().ProviderResultId);
    }

    [TestMethod]
    public async Task AHeldFormatCostsNoRepeatedOrdinarySearches()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var rig = scenario.Rig;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(rig.Harness);
        await rig.Harness.RecheckAsync();
        var ordinarySearches = rig.Harness.Client.Searches.Count(search => !search.Fallback);

        for (var pass = 0; pass < 3; pass++)
        {
            await rig.Harness.RecheckAsync();
        }

        Assert.AreEqual(ordinarySearches, rig.Harness.Client.Searches.Count(search => !search.Fallback),
            "Waiting for the administrator must not search the ordinary source again and again.");
    }

    [TestMethod]
    public async Task LettingTheOrdinaryCopyDownloadReleasesTheHoldAndIsAudited()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var rig = scenario.Rig;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(rig.Harness);
        await rig.Harness.RecheckAsync();
        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates);
        var formatId = scenario.Request.Formats.Single().FormatId;

        var released = await rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{formatId}/supervised-searches/release", null);

        released.EnsureSuccessStatusCode();
        var overview = await released.Content.ReadFromJsonAsync<FamilyLibrarian.Contracts.Acquisition.SupervisedSearchResponse>();
        Assert.IsFalse(overview!.Formats.Single().HeldForAdministrator);
        Assert.AreEqual(1, await rig.Harness.ReadAsync(database => database.AuditEvents.CountAsync(
            audit => audit.Action == "supervised_search.hold_released")));
        await rig.Harness.RecheckAsync();
        CollectionAssert.Contains(rig.Harness.Client.SubmittedCandidates.ToList(), Ordinary);
        // The restricted copy is kept and can still be chosen.
        Assert.AreEqual(1, (await SupervisedSetup.OverviewAsync(rig.Harness, scenario.Request.Id))
            .Formats.Single().Sources.Single().Candidates.Count);
    }

    [TestMethod]
    public async Task ReleasingWhenNothingIsHeldIsRefused()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        var formatId = scenario.Request.Formats.Single().FormatId;

        var refused = await scenario.Rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{formatId}/supervised-searches/release", null);

        Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
    }

    [TestMethod]
    public async Task WhenNotAskingTheOrdinaryCopyDownloadsAtOnceAndTheRestrictedCopyIsOnlyShown()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: false);
        var rig = scenario.Rig;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();

        await rig.Harness.RecheckAsync();

        CollectionAssert.Contains(rig.Harness.Client.SubmittedCandidates.ToList(), Ordinary);
        await SupervisedSetup.PassAsync(rig.Harness);
        var overview = await SupervisedSetup.OverviewAsync(rig.Harness, scenario.Request.Id);
        Assert.IsFalse(overview.Formats.Single().HeldForAdministrator);
        CollectionAssert.DoesNotContain(rig.Harness.Client.SubmittedCandidates.ToList(), "approval-1",
            "A restricted copy is never downloaded without the administrator.");
    }

    [TestMethod]
    [DataRow("nothing-found")]
    [DataRow("search-failed")]
    [DataRow("copy-is-blocked")]
    [DataRow("copy-is-not-a-sure-match")]
    [DataRow("copy-was-declined")]
    public async Task WhenNoRestrictedCopyIsUsableTheOrdinaryCopyDownloadsOnceTheSearchHasAnswered(string how)
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var rig = scenario.Rig;
        rig.Harness.Client.Script = search => search.Fallback
            ? how switch
            {
                "nothing-found" => [],
                "search-failed" => throw new HttpRequestException("down"),
                "copy-is-blocked" =>
                [
                    WaitingRecheckClient.Identifier("blocked-1", search) with
                    {
                        Acquisition = new ProviderCandidateAcquisition(
                            true, ProviderCandidateAvailability.Blocked, "Excluded by this source's policy.")
                    }
                ],
                "copy-is-not-a-sure-match" =>
                [
                    WaitingRecheckClient.Identifier("other-book", search) with
                    {
                        Work = WaitingRecheckClient.Identifier("other-book", search).Work with { Title = "The Hobbit Companion Guide" }
                    }
                ],
                _ => SupervisedSetup.OnlyWhenAskedForSupervisedCopies(search)
            }
            : [WaitingRecheckClient.Identifier(Ordinary, search)];
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates, "It waits for the restricted search to answer.");

        await SupervisedSetup.PassAsync(rig.Harness);
        if (how == "copy-was-declined")
        {
            var providerId = (await SupervisedSetup.ProviderAsync(rig.Harness)).ProviderId;
            // Someone ruled the restricted copy out for this request: it can no longer hold anything.
            await rig.Harness.ReadAsync(async database =>
            {
                var request = await database.BookRequests.Include(item => item.Formats)
                    .Include(item => item.DeclinedCandidates).SingleAsync();
                request.RecordAutomaticCandidateFailure(
                    request.Formats.Single().Id, providerId, "approval-1", "ruled out for the test", DateTimeOffset.UtcNow);
                await database.SaveChangesAsync();
                return 0;
            });
        }

        await rig.Harness.RecheckAsync();

        CollectionAssert.Contains(rig.Harness.Client.SubmittedCandidates.ToList(), Ordinary);
    }

    [TestMethod]
    public async Task AnOrdinaryDownloadNeverWaitsMoreThanThirtyMinutesForARestrictedSearchThatDoesNotRun()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var rig = scenario.Rig;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        await rig.Harness.RecheckAsync();
        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates);

        await SupervisedSetup.AgeRequestsAsync(rig.Harness, RestrictedCopyGate.MaximumSearchWait + TimeSpan.FromMinutes(1));
        await rig.Harness.RecheckAsync();

        CollectionAssert.Contains(rig.Harness.Client.SubmittedCandidates.ToList(), Ordinary);
    }

    [TestMethod]
    public async Task ARestrictedOnlyCopyIsShownForApprovalWhicheverWayTheSettingIsSet()
    {
        foreach (var ask in new[] { true, false })
        {
            await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: ask);
            var rig = scenario.Rig;
            scenario.Normal(_ => []);
            await scenario.RequestAsync();

            await SupervisedSetup.PassAsync(rig.Harness);
            await rig.Harness.RecheckAsync();

            Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates, $"ask={ask}");
            Assert.AreEqual(1, (await SupervisedSetup.OverviewAsync(rig.Harness, scenario.Request.Id))
                .Formats.Single().Sources.Single().Candidates.Count, $"ask={ask}");
        }
    }

    [TestMethod]
    public async Task TheSettingIsSavedChangedAuditedAndOnByDefault()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var admin = scenario.Rig.Harness.Admin;

        var initial = await admin.GetFromJsonAsync<AcquisitionPolicySettingsResponse>("/api/v1/admin/policy/settings");
        Assert.IsTrue(initial!.AskWhenRestrictedCopyExists);

        (await admin.PutAsJsonAsync("/api/v1/admin/policy/restricted-copy-choice",
            new SetAskWhenRestrictedCopyExistsRequest(false))).EnsureSuccessStatusCode();
        var saved = await admin.GetFromJsonAsync<AcquisitionPolicySettingsResponse>("/api/v1/admin/policy/settings");

        Assert.IsFalse(saved!.AskWhenRestrictedCopyExists);
        Assert.IsGreaterThan(0, await scenario.Rig.Harness.ReadAsync(database => database.AuditEvents.CountAsync(
            audit => audit.Action == "acquisition_policy.restricted_copy_choice_changed")));
    }

    [TestMethod]
    public async Task TheBuiltInSourcesAreHeldTooAndFetchOnceTheAdministratorReleases()
    {
        var builtIn = new TimingBuiltInSource
        {
            Offers = true,
            Deliver = () => EpubTestFixture.BuildMinimalEpubBytes("The Hobbit")
        };
        await using var scenario = await TimingScenario.CreateAsync(builtIn, askWhenRestricted: true);
        var rig = scenario.Rig;
        await scenario.RemoveFromNormalScheduleAsync();
        await scenario.RequestAsync();

        await scenario.BuiltInPassAsync();
        Assert.AreEqual(0, builtIn.Fetches, "It waits for the restricted search to answer.");

        await SupervisedSetup.PassAsync(rig.Harness);
        await scenario.BuiltInPassAsync();
        Assert.AreEqual(0, builtIn.Fetches, "A usable restricted copy is waiting for the administrator.");

        var formatId = scenario.Request.Formats.Single().FormatId;
        (await rig.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{formatId}/supervised-searches/release", null))
            .EnsureSuccessStatusCode();
        await scenario.BuiltInPassAsync();

        Assert.AreEqual(1, builtIn.Fetches, "Released, the built-in copy is fetched.");
    }

    [TestMethod]
    public async Task TheWholeFlowFromRequestToTheAdministratorsChoice()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var rig = scenario.Rig;
        var admin = rig.Harness.Admin;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        var request = scenario.Request;
        var formatId = request.Formats.Single().FormatId;

        // 1. A request searches every source: the restricted one and the ordinary one are both asked.
        await SupervisedSetup.PassAsync(rig.Harness);
        await rig.Harness.RecheckAsync();
        Assert.IsTrue(rig.Harness.Client.Searches.Any(search => search.Fallback), "The restricted source was searched.");
        Assert.IsTrue(rig.Harness.Client.Searches.Any(search => !search.Fallback), "The ordinary source was searched.");

        // 2. A usable restricted copy was found, so nothing downloads on its own.
        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates);

        // 3. The administrator is told what needs a decision; the requester learns only that a librarian is looking.
        var queue = (await admin.GetFromJsonAsync<AdminBookRequestListResponse>("/api/v1/admin/requests/?attention=Approval"))!;
        var attention = queue.Requests.Single(item => item.Request.Id == request.Id).Request.Formats.Single().Attention!;
        Assert.AreEqual("Administrator", attention.State);
        Assert.AreEqual("Approval", attention.Reason);
        var mine = (await admin.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests"))!;
        var requesterFormat = mine.Active.Single(item => item.Id == request.Id).Formats.Single();
        Assert.AreEqual("LibrarianReviewing", requesterFormat.ProgressCode);
        Assert.IsNull(requesterFormat.Attention);

        // 4. The administrator chooses the restricted copy. It starts, and the ordinary copy never does.
        var providerId = (await SupervisedSetup.ProviderAsync(rig.Harness)).ProviderId;
        var chosen = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{formatId}/direct-acquisitions/{providerId}/approval-1" +
            "?supervisedSearch=true&confirmLowConfidenceMatch=true", null);
        Assert.AreEqual(HttpStatusCode.Accepted, chosen.StatusCode, await chosen.Content.ReadAsStringAsync());
        await rig.Harness.RecheckAsync();
        await rig.Harness.RecheckAsync();

        CollectionAssert.AreEqual(new List<string> { "approval-1" }, rig.Harness.Client.SubmittedCandidates.ToList());
    }
}
