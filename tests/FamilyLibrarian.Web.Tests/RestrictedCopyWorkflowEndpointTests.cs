using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Contracts.Policy;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Web.Acquisition;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FamilyLibrarian.Web.Tests;

// The restricted-copy request workflow (SOURCE-POLICY-1 slice 3b), exercised through the host with real PostgreSQL and a
// scripted external source. "Ordinary" is the copy the unrestricted search offers; "restricted" is what a flagged search
// finds, and only a sure match that is neither blocked nor ruled out may hold the ordinary download.

/// <summary>What the sources of one scenario answer, by address, for an ordinary and for a restricted search.</summary>
internal sealed class SourceScripts
{
    public const string Primary = "http://fake-waiting.test";

    private readonly Dictionary<string, (Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> Ordinary,
        Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> Restricted)> _scripts = [];

    public SourceScripts(WaitingHarness harness)
    {
        harness.Client.ScriptFor = (address, search) =>
        {
            var found = _scripts.TryGetValue(address, out var script);
            return !found ? [] : search.Fallback ? script.Restricted(search) : script.Ordinary(search);
        };
    }

    public SourceScripts Set(
        string address,
        Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>>? ordinary = null,
        Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>>? restricted = null)
    {
        _scripts.TryGetValue(address, out var current);
        _scripts[address] = (ordinary ?? current.Ordinary ?? (_ => []), restricted ?? current.Restricted ?? (_ => []));
        return this;
    }
}

internal static class RestrictedCandidates
{
    /// <summary>A copy that needs approval and that the source describes as the requested book, with its identifiers.</summary>
    public static ExternalProviderCandidate Approval(string reference, ExternalProviderSearchRequest search) =>
        WaitingRecheckClient.Identifier(reference, search) with
        {
            Acquisition = new ProviderCandidateAcquisition(
                true, ProviderCandidateAvailability.Conditional, "Needs approval.",
                new ProviderCost(ProviderCostState.Incurred, "Counts against an allowance.", 4096,
                    new DateTimeOffset(2026, 11, 30, 14, 5, 0, TimeSpan.Zero)))
        };

    /// <summary>A result that names nothing but its release.</summary>
    public static ExternalProviderCandidate ReleaseOnly(string reference, string releaseName, string language = "en") =>
        new(reference, ExternalProviderWorkEvidence.Empty,
            new ExternalProviderEditionEvidence(language, null, null, []),
            new ExternalProviderReleaseEvidence(
                releaseName, "epub", 1_100_000, false, 1, false, null, null, [], null, ExternalProviderDrmStatus.None))
        {
            Acquisition = new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional, "Needs approval.")
        };

    public static ExternalProviderCandidate Titled(string reference, string title, string? language = null)
    {
        var candidate = WaitingRecheckClient.Candidate(reference, $"Tolkien - {title} ({reference}) (epub)", 1_100_000);
        return candidate with
        {
            Work = candidate.Work with { Title = title },
            Edition = language is null ? candidate.Edition : new ExternalProviderEditionEvidence(language, null, null, []),
            Acquisition = new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional, "Needs approval.")
        };
    }
}

/// <summary>Only a copy that is, beyond reasonable doubt, the requested work holds an ordinary download.</summary>
[TestClass]
public sealed class RestrictedCopyMatchingEndpointTests
{
    private const string Ordinary = "copy-a";

    [TestMethod]
    [DataRow("exact-structured-copy", true)]
    [DataRow("exact-release-name-only", true)]
    [DataRow("release-name-only-hobbit-shadows", false)]
    [DataRow("release-name-only-companion-guide", false)]
    [DataRow("structured-companion-guide", false)]
    [DataRow("structured-shared-title-words", false)]
    [DataRow("structured-wrong-language", false)]
    [DataRow("release-name-only-wrong-language", false)]
    [DataRow("blocked", false)]
    public async Task OnlyAnActualMatchHoldsTheOrdinaryDownload(string result, bool holds)
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        harness.Client.Script = search => search.Fallback
            ? [result switch
            {
                "exact-structured-copy" => RestrictedCandidates.Approval("restricted-1", search),
                "exact-release-name-only" => RestrictedCandidates.ReleaseOnly("restricted-1", "J. R. R. Tolkien - The Hobbit (epub)"),
                "release-name-only-hobbit-shadows" => RestrictedCandidates.ReleaseOnly("restricted-1", "J. R. R. Tolkien - Hobbit Shadows"),
                "release-name-only-companion-guide" => RestrictedCandidates.ReleaseOnly("restricted-1", "J. R. R. Tolkien - The Hobbit Companion Guide (epub)"),
                "structured-companion-guide" => RestrictedCandidates.Titled("restricted-1", "The Hobbit Companion Guide"),
                "structured-shared-title-words" => RestrictedCandidates.Titled("restricted-1", "Hobbit Shadows"),
                "structured-wrong-language" => RestrictedCandidates.Titled("restricted-1", "The Hobbit", "fr"),
                "release-name-only-wrong-language" => RestrictedCandidates.ReleaseOnly("restricted-1", "J. R. R. Tolkien - The Hobbit (epub)", "fr"),
                _ => RestrictedCandidates.Approval("restricted-1", search) with
                {
                    Acquisition = new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Blocked, "Excluded by this source's policy.")
                }
            }]
            : [WaitingRecheckClient.Identifier(Ordinary, search)];
        await scenario.RequestAsync();

        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();

        var overview = (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single();
        Assert.AreEqual(holds, overview.HeldForAdministrator, result);
        if (holds)
        {
            Assert.IsEmpty(harness.Client.SubmittedCandidates, "A usable restricted copy is waiting for the administrator.");
        }
        else
        {
            CollectionAssert.Contains(harness.Client.SubmittedCandidates.ToList(), Ordinary, "Nothing usable: the ordinary copy downloads.");
        }

        // Uncertain results are not discarded: the administrator can still see them (a wrong language is ruled out outright).
        if (result is not ("structured-wrong-language" or "release-name-only-wrong-language"))
        {
            Assert.HasCount(1, overview.Sources.Single().Candidates, result);
        }
    }
}

/// <summary>The hold ends when its cause does, and only what it deferred is made due again.</summary>
[TestClass]
public sealed class RestrictedCopyHoldLifecycleEndpointTests
{
    private const string Ordinary = "copy-a";
    private const string SecondOrdinary = "http://fake-ordinary-two.test";

    [TestMethod]
    public async Task ByDefaultTheQuestionIsOnAndWithNoRestrictedSourceNothingWaits()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasCopies();

        var settings = await rig.Harness.Admin.GetFromJsonAsync<AcquisitionPolicySettingsResponse>("/api/v1/admin/policy/settings");
        Assert.IsTrue(settings!.AskWhenRestrictedCopyExists, "A fresh install asks.");
        await rig.NewRequestAsync();
        await rig.Harness.RecheckAsync();

        CollectionAssert.Contains(rig.Harness.Client.SubmittedCandidates.ToList(), "the-copy",
            "With no restricted source there is nothing to wait for.");
        Assert.IsFalse(rig.Harness.Client.Searches.Any(search => search.Fallback), "A request does not search a source that is not allowed it.");
    }

    [TestMethod]
    [DataRow("restricted-search-switched-off")]
    [DataRow("source-switched-off")]
    [DataRow("source-stops-offering-restricted-search")]
    public async Task WhenTheLastRestrictedSourceIsGoneARequestHeldOnlyByItResumesOnTheNextPass(string how)
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        var provider = await SupervisedSetup.ProviderAsync(harness);
        await scenario.RemoveFromNormalScheduleAsync();
        var ordinary = await harness.AddSourceAsync("ordinary-two", SecondOrdinary, restricted: false, schedule: "Weekly");
        new SourceScripts(harness)
            .Set(SourceScripts.Primary, restricted: search => [RestrictedCandidates.Approval("restricted-1", search)])
            .Set(SecondOrdinary, ordinary: search => [WaitingRecheckClient.Identifier(Ordinary, search)]);
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();
        Assert.IsEmpty(harness.Client.SubmittedCandidates, "Held while the restricted source has a usable copy.");
        Assert.IsTrue(await HeldAttemptsAsync(harness, ordinary.ProviderId) > 0, "The deferred lookup is marked, not merely scheduled.");

        switch (how)
        {
            case "restricted-search-switched-off":
                (await harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
                    new SetExternalProviderFallbackSearchRequest(false, 60))).EnsureSuccessStatusCode();
                break;
            case "source-switched-off":
                (await harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled",
                    new SetExternalProviderEnabledRequest(false))).EnsureSuccessStatusCode();
                break;
            default:
                harness.Client.Features = [];
                (await harness.Admin.PostAsync($"/api/v1/admin/external-providers/{provider.Id}/test", null)).EnsureSuccessStatusCode();
                break;
        }

        // No ageing and no "make everything due": the weekly schedule of the held lookup must not be what is waited for.
        await harness.RecheckAsync();

        CollectionAssert.AreEqual(new List<string> { Ordinary }, harness.Client.SubmittedCandidates.ToList(), how);
    }

    [TestMethod]
    public async Task SavingOffResumesHeldRequestsAtOnceAndKeepsTheSchedulesOfUnrelatedAttempts()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        await scenario.SetScheduleAsync("Weekly");
        var primary = await SupervisedSetup.ProviderAsync(harness);
        var other = await harness.AddSourceAsync("ordinary-other", SecondOrdinary, restricted: false, schedule: "Weekly");
        new SourceScripts(harness)
            .Set(SourceScripts.Primary,
                ordinary: search => [WaitingRecheckClient.Identifier(Ordinary, search)],
                restricted: search => [RestrictedCandidates.Approval("restricted-1", search)]);
        await scenario.RequestAsync();

        // An earlier lookup at another source found nothing and is not due for a week.
        var nextCheck = DateTimeOffset.UtcNow.AddDays(7);
        await harness.ReadAsync(async database =>
        {
            var format = await database.RequestFormats.AsNoTracking().SingleAsync(item => item.RequestId == scenario.Request.Id);
            database.ProviderAttempts.Add(new ProviderAttempt(
                scenario.Request.Id, format.Id, other.ProviderId, ProviderAttemptOutcome.NoMatch,
                "Nothing found.", DateTimeOffset.UtcNow.AddMinutes(-5), nextCheck));
            return await database.SaveChangesAsync();
        });

        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();
        Assert.IsEmpty(harness.Client.SubmittedCandidates);
        Assert.IsTrue(await HeldAttemptsAsync(harness, primary.ProviderId) > 0, "The deferred lookup is marked.");

        await SupervisedSetup.SetAskWhenRestrictedAsync(harness, false);
        await harness.RecheckAsync();

        CollectionAssert.AreEqual(new List<string> { Ordinary }, harness.Client.SubmittedCandidates.ToList(),
            "The weekly source's cooldown does not outlive the hold.");
        var unrelated = await harness.ReadAsync(database => database.ProviderAttempts.AsNoTracking()
            .Where(attempt => attempt.ProviderId == other.ProviderId).ToListAsync());
        Assert.HasCount(1, unrelated, "The unrelated source was not looked at again.");
        Assert.IsLessThan(TimeSpan.FromSeconds(1), (unrelated[0].NextEligibleCheckAtUtc!.Value - nextCheck).Duration(),
            "Its own weekly schedule is untouched.");
    }

    [TestMethod]
    public async Task TheRestrictedSearchRunsOnItsOwnWhileOrdinaryFulfillmentGoesAhead()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: false);
        var harness = scenario.Rig.Harness;
        scenario.NormalCopies(Ordinary);
        var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Client.BeforeSearch = async (_, search, cancellation) =>
        {
            if (search.Fallback)
            {
                searching.TrySetResult();
                await release.Task.WaitAsync(cancellation);
            }
        };
        await scenario.RequestAsync();
        var worker = new RestrictedSearchHostedService(
            harness.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            harness.Factory.Services.GetRequiredService<AutomaticFulfillmentSignal>(),
            NullLogger<RestrictedSearchHostedService>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await searching.Task.WaitAsync(TimeSpan.FromSeconds(30));

            // The restricted search is still running, slowly. Ordinary fulfillment neither waits for it nor is blocked by it.
            await harness.RecheckAsync();
            CollectionAssert.Contains(harness.Client.SubmittedCandidates.ToList(), Ordinary);

            release.TrySetResult();
            var finished = false;
            for (var wait = 0; wait < 100 && !finished; wait++)
            {
                finished = (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single().Sources.Single().Candidates.Count == 1;
                if (!finished)
                {
                    await Task.Delay(100);
                }
            }

            Assert.IsTrue(finished, "The slow search still finished and was recorded.");
        }
        finally
        {
            release.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task ASourceMadeRestrictedLaterIsWaitedForEvenOnAnOldRequest()
    {
        await using var rig = await WorkflowRig.CreateAsync();
        rig.SourceHasCopies();
        await SupervisedSetup.SetAskWhenRestrictedAsync(rig.Harness, true);
        var request = await rig.NewRequestAsync();
        await SupervisedSetup.AgeRequestsAsync(rig.Harness, TimeSpan.FromDays(3));
        var provider = await SupervisedSetup.ProviderAsync(rig.Harness);
        rig.Harness.Client.Script = search => search.Fallback
            ? [RestrictedCandidates.Approval("restricted-1", search)]
            : [WaitingRecheckClient.Identifier("the-copy", search)];
        await SupervisedSetup.DeclareAsync(rig.Harness, provider.Id);
        (await rig.Harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
            new SetExternalProviderFallbackSearchRequest(true, 60))).EnsureSuccessStatusCode();

        await rig.Harness.RecheckAsync();
        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates, "The new restricted source has not been asked yet.");

        await SupervisedSetup.PassAsync(rig.Harness);
        await rig.Harness.RecheckAsync();

        Assert.IsEmpty(rig.Harness.Client.SubmittedCandidates, "It then found a usable copy.");
        Assert.IsTrue((await SupervisedSetup.OverviewAsync(rig.Harness, request.Id)).Formats.Single().HeldForAdministrator);
    }

    [TestMethod]
    public async Task ASourceSwitchedOffAndOnAgainIsSearchedAgainAndItsOldAnswerNoLongerHolds()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        var provider = await SupervisedSetup.ProviderAsync(harness);
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();
        Assert.IsEmpty(harness.Client.SubmittedCandidates);
        var fallbackSearches = harness.Client.Searches.Count(search => search.Fallback);

        // Off and on in the same request cycle, and the source no longer has the copy.
        (await harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
            new SetExternalProviderFallbackSearchRequest(false, 60))).EnsureSuccessStatusCode();
        var overview = (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single();
        Assert.IsFalse(overview.Sources.Single().CanRequest, "Old results are readable but no longer actionable.");
        Assert.HasCount(1, overview.Sources.Single().Candidates);
        scenario.Normal(search => [WaitingRecheckClient.Identifier(Ordinary, search)]);
        harness.Client.Script = search => search.Fallback ? [] : [WaitingRecheckClient.Identifier(Ordinary, search)];
        await Task.Delay(20);
        (await harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
            new SetExternalProviderFallbackSearchRequest(true, 60))).EnsureSuccessStatusCode();

        await harness.RecheckAsync();
        Assert.IsEmpty(harness.Client.SubmittedCandidates, "The old answer is stale; the source is asked again before anything downloads.");

        await SupervisedSetup.PassAsync(harness);
        Assert.AreEqual(fallbackSearches + 1, harness.Client.Searches.Count(search => search.Fallback), "It was searched again.");
        await harness.RecheckAsync();

        CollectionAssert.Contains(harness.Client.SubmittedCandidates.ToList(), Ordinary, "The refreshed answer has nothing usable.");
        var refreshed = (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single();
        Assert.IsFalse(refreshed.HeldForAdministrator);
        Assert.IsEmpty(refreshed.Sources.Single().Candidates, "The new answer replaced the old one.");
    }

    [TestMethod]
    [DataRow("Identifier", true)]
    [DataRow("StrictTitleAuthor", true)]
    [DataRow("StrictTitle", false)]
    [DataRow("TitleAuthor", false)]
    public async Task AnAnswerStoredBeforeTheSureMatchFlagExistedIsJudgedByWhatItStored(string storedBasis, bool holds)
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        scenario.NormalCopies(Ordinary);
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(harness);
        // Rewrite what the search stored as the previous version of the application would have: no flag at all.
        await harness.ReadAsync(database => database.Database.ExecuteSqlRawAsync(
            "UPDATE acquisition.supervised_searches SET candidates_json = " +
            "(SELECT COALESCE(jsonb_agg(jsonb_set(element - 'sureMatch', '{{matchBasis}}', to_jsonb({0}::text))), '[]'::jsonb) " +
            "FROM jsonb_array_elements(candidates_json) AS element)", storedBasis));

        await harness.RecheckAsync();

        var overview = (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single();
        Assert.AreEqual(holds, overview.HeldForAdministrator, storedBasis);
        Assert.AreEqual(!holds, harness.Client.SubmittedCandidates.Contains(Ordinary), storedBasis);
        Assert.HasCount(1, overview.Sources.Single().Candidates, "Historical results stay readable.");
    }

    private static Task<int> AttemptsAsync(WaitingHarness harness, string providerId) =>
        harness.ReadAsync(database => database.ProviderAttempts.CountAsync(attempt => attempt.ProviderId == providerId));

    private static Task<int> HeldAttemptsAsync(WaitingHarness harness, string providerId) =>
        harness.ReadAsync(database => database.ProviderAttempts.CountAsync(
            attempt => attempt.ProviderId == providerId && attempt.HeldForRestrictedCopy));
}

/// <summary>More than one restricted source: every one is shown, any usable copy holds, and a release stays released.</summary>
[TestClass]
public sealed class RestrictedCopyTwoSourcesEndpointTests
{
    private const string Ordinary = "copy-a";
    private const string SecondSource = "http://fake-restricted-two.test";

    private sealed class Setup(TimingScenario scenario, ExternalProviderResponse second)
    {
        public TimingScenario Scenario { get; } = scenario;

        public ExternalProviderResponse Second { get; } = second;

        public WaitingHarness Harness => Scenario.Rig.Harness;

        public Guid FormatId => Scenario.Request.Formats.Single().FormatId;

        public Task<SupervisedFormatResponse> FormatAsync() => FormatAsync(Harness, Scenario);

        public static async Task<SupervisedFormatResponse> FormatAsync(WaitingHarness harness, TimingScenario scenario) =>
            (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single();
    }

    private static async Task<Setup> SetUpAsync(
        Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> first,
        Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> second)
    {
        var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        var other = await harness.AddSourceAsync("restricted-two", SecondSource, restricted: true);
        new SourceScripts(harness)
            .Set(SourceScripts.Primary, ordinary: search => [WaitingRecheckClient.Identifier(Ordinary, search)], restricted: first)
            .Set(SecondSource, restricted: second);
        await scenario.RequestAsync();
        return new Setup(scenario, other);
    }

    private static IReadOnlyList<ExternalProviderCandidate> Usable(ExternalProviderSearchRequest search) =>
        [RestrictedCandidates.Approval("restricted-1", search)];

    private static IReadOnlyList<ExternalProviderCandidate> Nothing(ExternalProviderSearchRequest search) => [];

    [TestMethod]
    public async Task AUsableCopyIsShownWhileTheDecisionWaitsForAnotherRestrictedReply()
    {
        var setup = await SetUpAsync(Usable, Nothing);
        await using var _ = setup.Scenario;
        var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Harness.Client.BeforeSearch = async (address, search, cancellationToken) =>
        {
            if (address == SecondSource && search.Fallback)
            {
                searching.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }
        };
        var pending = SupervisedSetup.PassAsync(setup.Harness);
        try
        {
            await searching.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var inProgress = await setup.FormatAsync();
            Assert.IsTrue(inProgress.Sources.Any(source => source.Candidates.Count == 1));
            Assert.IsFalse(inProgress.HeldForAdministrator, "The decision waits for the remaining source.");
            await setup.Harness.RecheckAsync();
            Assert.IsEmpty(setup.Harness.Client.SubmittedCandidates);
        }
        finally
        {
            release.TrySetResult();
            await pending;
        }

        Assert.IsTrue((await setup.FormatAsync()).HeldForAdministrator);
    }

    [TestMethod]
    public async Task EverySourceThatAnswersIsShownAndEitherUsableCopyHoldsTheDownload()
    {
        var setup = await SetUpAsync(Usable, Usable);
        await using var _ = setup.Scenario;

        await SupervisedSetup.PassAsync(setup.Harness);
        await setup.Harness.RecheckAsync();

        var format = await setup.FormatAsync();
        Assert.HasCount(2, format.Sources, "The administrator sees what each source found.");
        Assert.IsTrue(format.Sources.All(source => source.Candidates.Count == 1));
        Assert.IsTrue(format.HeldForAdministrator);
        Assert.IsEmpty(setup.Harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task OneSourceFindingNothingDoesNotStopTheOtherHolding()
    {
        var setup = await SetUpAsync(Nothing, Usable);
        await using var _ = setup.Scenario;

        await SupervisedSetup.PassAsync(setup.Harness);
        await setup.Harness.RecheckAsync();

        Assert.IsTrue((await setup.FormatAsync()).HeldForAdministrator);
        Assert.IsEmpty(setup.Harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task OneSourceFailingDoesNotStopTheOtherHoldingAndItsLaterAnswerIsStillAnAnswer()
    {
        var setup = await SetUpAsync(Usable, Usable);
        await using var _ = setup.Scenario;
        var down = true;
        setup.Harness.Client.BeforeSearch = (baseUrl, search, _) => search.Fallback && down && baseUrl == SecondSource
            ? Task.FromException(new HttpRequestException("down", null, System.Net.HttpStatusCode.ServiceUnavailable))
            : Task.CompletedTask;

        await SupervisedSetup.PassAsync(setup.Harness);
        await setup.Harness.RecheckAsync();

        var format = await setup.FormatAsync();
        Assert.IsTrue(format.HeldForAdministrator, "The source that answered holds without waiting for the one that did not.");
        Assert.IsEmpty(setup.Harness.Client.SubmittedCandidates);

        // The administrator lets the ordinary copy download; the late source then answers with a usable copy too.
        (await setup.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{setup.Scenario.Request.Id}/formats/{setup.FormatId}/supervised-searches/release", null))
            .EnsureSuccessStatusCode();
        down = false;
        await setup.Harness.ReadAsync(database => database.Database.ExecuteSqlRawAsync(
            "UPDATE acquisition.supervised_searches SET next_attempt_at_utc = now() - interval '1 minute' WHERE completed_at_utc IS NULL"));
        await SupervisedSetup.PassAsync(setup.Harness);
        Assert.HasCount(1, (await setup.FormatAsync()).Sources.Single(source => source.ProviderId == setup.Second.ProviderId).Candidates,
            "The late answer is recorded for the administrator.");
        await setup.Harness.RecheckAsync();

        Assert.IsFalse((await setup.FormatAsync()).HeldForAdministrator, "A release holds for the request cycle.");
        CollectionAssert.Contains(setup.Harness.Client.SubmittedCandidates.ToList(), Ordinary);
    }

    [TestMethod]
    public async Task ASourceSwitchedOffNoLongerHoldsAndItsOldResultsStayReadable()
    {
        var setup = await SetUpAsync(Nothing, Usable);
        await using var _ = setup.Scenario;
        await SupervisedSetup.PassAsync(setup.Harness);
        await setup.Harness.RecheckAsync();
        Assert.IsTrue((await setup.FormatAsync()).HeldForAdministrator);

        (await setup.Harness.Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{setup.Second.Id}/enabled",
            new SetExternalProviderEnabledRequest(false))).EnsureSuccessStatusCode();
        await setup.Harness.RecheckAsync();

        CollectionAssert.Contains(setup.Harness.Client.SubmittedCandidates.ToList(), Ordinary);
        var format = await setup.FormatAsync();
        Assert.IsFalse(format.HeldForAdministrator);
        var disabled = format.Sources.Single(source => source.ProviderId == setup.Second.ProviderId);
        Assert.HasCount(1, disabled.Candidates, "What it found is still readable.");
        Assert.IsFalse(disabled.CanRequest, "It cannot be asked for a copy while it is off.");
    }
}

/// <summary>Source discovery and fulfillment do not end each other.</summary>
[TestClass]
public sealed class RestrictedCopyDiscoveryEndpointTests
{
    [TestMethod]
    public async Task RestrictedDiscoveryStartsAfterAnOrdinaryCopyArrivesFirst()
    {
        var builtIn = new TimingBuiltInSource
        {
            Offers = true,
            Deliver = () => EpubTestFixture.BuildMinimalEpubBytes("The Hobbit")
        };
        await using var scenario = await TimingScenario.CreateAsync(builtIn, askWhenRestricted: false);
        await scenario.RemoveFromNormalScheduleAsync();
        await scenario.RequestAsync();
        var harness = scenario.Rig.Harness;
        await scenario.BuiltInPassAsync();
        var formatId = scenario.Request.Formats.Single().FormatId;
        Assert.IsTrue(await harness.ReadAsync(database => database.MediaAssets.AnyAsync(asset =>
            asset.AssociatedRequestFormatId == formatId)), "Ordinary fulfillment stored a copy before discovery.");

        await SupervisedSetup.PassAsync(harness);

        var format = (await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single();
        Assert.HasCount(1, format.Sources.Single().Candidates);
        Assert.AreEqual(1, builtIn.Fetches);
    }

    [TestMethod]
    public async Task ASearchStartedBeforeTheSourceWasReenabledIsRefreshed()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        await scenario.RequestAsync();
        var provider = await SupervisedSetup.ProviderAsync(harness);
        var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Client.BeforeSearch = async (_, search, cancellationToken) =>
        {
            if (search.Fallback)
            {
                searching.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }
        };
        var pending = SupervisedSetup.PassAsync(harness);
        try
        {
            await searching.Task.WaitAsync(TimeSpan.FromSeconds(30));
            foreach (var enabled in new[] { false, true })
            {
                using var response = await harness.Admin.PutAsJsonAsync(
                    $"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
                    new SetExternalProviderFallbackSearchRequest(enabled, 60));
                response.EnsureSuccessStatusCode();
            }
        }
        finally
        {
            release.TrySetResult();
            await pending;
        }

        Assert.AreEqual(1, await SupervisedSetup.PassAsync(harness));
    }

    [TestMethod]
    [DataRow("better")]
    [DataRow("weaker")]
    [DataRow("review only")]
    public async Task TheOrdinaryRoundComparesBuiltInAndExternalCopies(string externalCopy)
    {
        var externalHasBetterCopy = externalCopy == "better";
        var builtIn = new TimingBuiltInSource
        {
            Offers = true,
            Format = externalHasBetterCopy ? "pdf" : "epub",
            Deliver = () => EpubTestFixture.BuildMinimalEpubBytes("The Hobbit")
        };
        await using var scenario = await TimingScenario.CreateAsync(builtIn, askWhenRestricted: false);
        var harness = scenario.Rig.Harness;
        if (externalCopy == "review only")
        {
            var provider = await SupervisedSetup.ProviderAsync(harness);
            using var response = await harness.Admin.PutAsJsonAsync(
                $"/api/v1/admin/external-providers/{provider.Id}/confidence-level",
                new SetExternalProviderConfidenceLevelRequest("SuggestOnly", null, null));
            response.EnsureSuccessStatusCode();
        }

        scenario.Normal(search =>
        {
            if (externalHasBetterCopy)
            {
                return [WaitingRecheckClient.Identifier("external", search)];
            }

            var copy = WaitingRecheckClient.Candidate("weaker", "Tolkien - The Hobbit (epub)", 1_100_000);
            return [copy with { Release = copy.Release! with { DrmStatus = ExternalProviderDrmStatus.Unknown } }];
        });
        await scenario.RequestAsync();
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var fulfillment = scope.ServiceProvider.GetRequiredService<AutomaticRequestFulfillmentService>();
        var rechecks = scope.ServiceProvider.GetRequiredService<ExternalProviderRecheckService>();

        await fulfillment.ProcessSourceRoundAsync(rechecks, CancellationToken.None);

        Assert.IsTrue(harness.Client.Searches.Any(search => !search.Fallback));
        Assert.AreEqual(externalHasBetterCopy ? 0 : 1, builtIn.Fetches);
        Assert.AreEqual(externalHasBetterCopy ? 1 : 0, harness.Client.SubmittedCandidates.Count);
    }

    private const string Ordinary = "copy-a";
    private const string SecondOrdinary = "http://fake-ordinary-two.test";

    [TestMethod]
    public async Task AFailedRestrictedSearchIsRetriedAfterAnOrdinaryCopyFulfilledTheRequestAndStopsAtTheLimit()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: false);
        var harness = scenario.Rig.Harness;
        scenario.NormalCopies(Ordinary);
        var down = true;
        harness.Client.BeforeSearch = (_, search, _) => search.Fallback && down
            ? Task.FromException(new HttpRequestException("down", null, System.Net.HttpStatusCode.ServiceUnavailable))
            : Task.CompletedTask;
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();
        CollectionAssert.Contains(harness.Client.SubmittedCandidates.ToList(), Ordinary, "The ordinary copy is not held up by a failed search.");
        var afterFirst = harness.Client.Searches.Count(search => search.Fallback);

        for (var pass = 0; pass < 8; pass++)
        {
            await MakeRetriesDueAsync(harness);
            await SupervisedSetup.PassAsync(harness);
        }

        var total = harness.Client.Searches.Count(search => search.Fallback);
        Assert.IsGreaterThan(afterFirst, total, "The search is retried although the request is no longer waiting.");
        Assert.IsLessThanOrEqualTo(afterFirst + 3, total, "Retrying is bounded.");

        // A source that comes back within the limit still has its answer recorded for the administrator.
        await using var second = await TimingScenario.CreateAsync(askWhenRestricted: false);
        var other = second.Rig.Harness;
        second.NormalCopies(Ordinary);
        var flaky = true;
        other.Client.BeforeSearch = (_, search, _) => search.Fallback && flaky
            ? Task.FromException(new HttpRequestException("down", null, System.Net.HttpStatusCode.ServiceUnavailable))
            : Task.CompletedTask;
        await second.RequestAsync();
        await SupervisedSetup.PassAsync(other);
        await other.RecheckAsync();
        flaky = false;
        await MakeRetriesDueAsync(other);
        await SupervisedSetup.PassAsync(other);

        var source = (await SupervisedSetup.OverviewAsync(other, second.Request.Id)).Formats.Single().Sources.Single();
        Assert.HasCount(1, source.Candidates);
        Assert.IsNull(source.Error);
    }

    [TestMethod]
    [DataRow(true, "better")]
    [DataRow(false, "weaker")]
    public async Task TheBestOrdinaryCopyWinsNotTheFirstSourceListed(bool betterAtLaterSource, string expected)
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: false);
        var harness = scenario.Rig.Harness;
        await harness.AddSourceAsync("ordinary-two", SecondOrdinary, restricted: false);
        new SourceScripts(harness)
            .Set(SourceScripts.Primary, ordinary: _ => [WaitingRecheckClient.Candidate("weaker", "Tolkien - The Hobbit (weaker) (epub)", 1_100_000)])
            .Set(SecondOrdinary, ordinary: search => betterAtLaterSource ? [WaitingRecheckClient.Identifier("better", search)] : []);
        await scenario.RequestAsync();

        await harness.RecheckAsync();

        CollectionAssert.AreEqual(new List<string> { expected }, harness.Client.SubmittedCandidates.ToList());
    }

    private static Task<int> MakeRetriesDueAsync(WaitingHarness harness) =>
        harness.ReadAsync(database => database.Database.ExecuteSqlRawAsync(
            "UPDATE acquisition.supervised_searches SET next_attempt_at_utc = now() - interval '1 minute' " +
            "WHERE completed_at_utc IS NULL AND next_attempt_at_utc IS NOT NULL"));
}

/// <summary>A saved requester preference is an automatic download path like any other: the hold applies to it.</summary>
[TestClass]
public sealed class RestrictedCopyHoldSavedPreferenceEndpointTests
{
    [TestMethod]
    [DataRow("release")]
    [DataRow("mode-off")]
    public async Task ASavedLanguagePreferenceDoesNotStartADownloadWhileTheHoldLastsAndAcceptsOnceItEnds(string ending)
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        scenario.Normal(_ =>
            [WaitingRecheckClient.Candidate("copy-fr", "Tolkien - The Hobbit (french) (epub)", 1_100_000) with
            {
                Edition = new ExternalProviderEditionEvidence("fra", null, null, [])
            }]);
        await scenario.RequestAsync();
        await harness.ReadAsync(async database =>
        {
            var requester = (await database.BookRequests.Include(request => request.Participants).SingleAsync())
                .Participants.Single().UserId;
            database.Add(new RequesterAcquisitionPreference(
                requester, RequesterAcquisitionPreferenceKind.AcceptLanguage, "fr", DateTimeOffset.UtcNow));
            await database.SaveChangesAsync();
            return 0;
        });

        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();
        await scenario.BuiltInPassAsync();

        Assert.IsEmpty(harness.Client.SubmittedCandidates, "The saved answer must not get around the hold.");
        Assert.IsTrue((await SupervisedSetup.OverviewAsync(harness, scenario.Request.Id)).Formats.Single().HeldForAdministrator);

        if (ending == "release")
        {
            (await harness.Admin.PostAsync(
                $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{scenario.Request.Formats.Single().FormatId}/supervised-searches/release", null))
                .EnsureSuccessStatusCode();
        }
        else
        {
            await SupervisedSetup.SetAskWhenRestrictedAsync(harness, false);
        }

        await harness.RecheckAsync();
        await scenario.BuiltInPassAsync();

        CollectionAssert.AreEqual(new List<string> { "copy-fr" }, harness.Client.SubmittedCandidates.ToList(), ending);
    }
}
