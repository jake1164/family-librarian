using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Web.Client.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Providers;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>What an administrator sees on a request about copies that need approval.</summary>
[TestClass]
public sealed class SupervisedCopiesPanelRenderTests
{
    private static readonly Guid FormatId = Guid.NewGuid();

    [TestMethod]
    public async Task NothingIsShownUntilASourceIsSetUpAndThereIsNothingToShow()
    {
        var html = await RenderAsync(new SupervisedSearchResponse(
            false, [new SupervisedFormatResponse(FormatId, "Ebook", false, [])]));

        Assert.IsTrue(string.IsNullOrWhiteSpace(html), html);
    }

    [TestMethod]
    public async Task ACopyIsShownWithTheSourcesOwnTermsAndABlockedOneHasNoActionAtAll()
    {
        var html = await RenderAsync(Response(
            Candidate("The Salt Orchard", requiresApproval: true, availability: "Conditional", cost: "Reported free for this account.") with
            {
                CostState = "None", CostObservedAtUtc = new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero)
            },
            Candidate("The Salt Orchard second copy", requiresApproval: false, availability: "Blocked", cost: null,
                reason: "Excluded by this source's policy.")));

        StringAssert.Contains(html, "Copies that need your approval");
        StringAssert.Contains(html, "Search again");
        StringAssert.Contains(html, "Example Source");
        StringAssert.Contains(html, ">Download</");
        StringAssert.Contains(html, "Downloadable");
        StringAssert.Contains(html, "Reported free for this account.");
        StringAssert.Contains(html, "Cost read ");
        StringAssert.Contains(html, "4 KiB", "A small file is not shown as 0 MiB.");
        StringAssert.Contains(html, "target=\"_blank\" rel=\"noopener noreferrer\" class=\"source-inspection-link\"");
        // Nothing is disabled: the blocked copy has no button to disable, rather than a dead one.
        Assert.AreEqual(0, Occurrences(html, "disabled"));
        Assert.AreEqual(1, ActionButtons(html), "Only the permitted copy has an action.");
        Assert.IsFalse(Blocked(html).Contains("<button", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task BlockedCopiesAreListedUnderAnAccurateCountWithTheirSourceDetailsAndReasons()
    {
        var html = await RenderAsync(Response(
            Candidate("Permitted one", requiresApproval: true, availability: "Conditional", cost: null),
            Candidate("Blocked one", requiresApproval: true, availability: "Blocked", cost: null,
                reason: "Excluded marker [VIP]", release: "Blocked.One.[VIP].epub"),
            Candidate("Permitted two", requiresApproval: false, availability: "Available", cost: null),
            Candidate("Blocked two", requiresApproval: true, availability: "Blocked", cost: null, reason: null),
            Candidate("Blocked three", requiresApproval: true, availability: "blocked", cost: null,
                reason: "No cost policy is set.")));

        var blocked = Blocked(html);
        StringAssert.Contains(html, "<summary>3 copies blocked by the source&#x27;s policy</summary>");
        StringAssert.Contains(html, "data-blocked-candidates=\"3\"");
        Assert.IsTrue(IsOpen(html), "Every match is listed, blocked ones included.");

        // Permitted copies stay prominent, outside the disclosure and with their actions.
        Assert.IsFalse(blocked.Contains("Permitted", StringComparison.Ordinal));
        StringAssert.Contains(html, "Permitted one");
        StringAssert.Contains(html, "Permitted two");
        Assert.AreEqual(2, ActionButtons(html));

        // Blocked copies keep source identity, release details and the sanitized reason, and offer no action.
        foreach (var title in new[] { "Blocked one", "Blocked two", "Blocked three" })
        {
            StringAssert.Contains(blocked, title);
        }

        StringAssert.Contains(blocked, "From Example Source");
        StringAssert.Contains(blocked, "Release: Blocked.One.[VIP].epub");
        StringAssert.Contains(blocked, "Open provider record");
        StringAssert.Contains(blocked, "Blocked: Excluded marker [VIP]");
        StringAssert.Contains(blocked, "Blocked: No cost policy is set.");
        StringAssert.Contains(blocked, "Blocked: the source gave no reason.");
        StringAssert.Contains(blocked, "Reported ");
        StringAssert.Contains(blocked, "the source decides again whenever a request is made");
        Assert.IsFalse(blocked.Contains("Download when available", StringComparison.Ordinal));
        Assert.IsFalse(blocked.Contains("Download this copy", StringComparison.Ordinal));
        Assert.IsFalse(blocked.Contains("<button", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task ASingleBlockedCopyIsCountedInTheSingular()
    {
        var html = await RenderAsync(Response(
            Candidate("Only", requiresApproval: true, availability: "Blocked", cost: null, reason: "Excluded.")));

        StringAssert.Contains(html, "<summary>1 copy blocked by the source&#x27;s policy</summary>");
        StringAssert.Contains(html, "Every copy found is blocked by the source&#x27;s policy.");
        Assert.AreEqual(0, ActionButtons(html), "When every copy is blocked nothing can be requested from this source.");
    }

    [TestMethod]
    [DataRow("Unknown")]
    [DataRow("Available")]
    [DataRow("Conditional")]
    [DataRow("")]
    public async Task OnlyAnExplicitBlockIsCollapsed(string availability)
    {
        var html = await RenderAsync(Response(
            Candidate("A copy", requiresApproval: true, availability: availability, cost: null)));

        Assert.IsFalse(html.Contains("<details", StringComparison.Ordinal), "A copy that is not blocked is never hidden.");
        Assert.AreEqual(1, ActionButtons(html));
    }

    [TestMethod]
    public async Task AReasonFromASourceIsShownAsTextAndNotAsMarkup()
    {
        var html = await RenderAsync(Response(
            Candidate("Hostile", requiresApproval: true, availability: "Blocked", cost: null,
                reason: "<img src=x onerror=alert(1)> Excluded")));

        Assert.IsFalse(html.Contains("<img", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(html, "&lt;img src=x onerror=alert(1)&gt; Excluded");
    }

    [TestMethod]
    public async Task ASizeIsShownInBinaryUnitsAndAMissingSizeIsSaidToBeMissing()
    {
        var html = await RenderAsync(Response(
            Candidate("Sized", requiresApproval: true, availability: "Conditional", cost: null, sizeBytes: 79_272_345),
            Candidate("Unsized", requiresApproval: true, availability: "Conditional", cost: null, sizeBytes: null),
            Candidate("Zero", requiresApproval: true, availability: "Conditional", cost: null, sizeBytes: 0)));

        StringAssert.Contains(html, "75.6 MiB");
        Assert.AreEqual(2, Regex.Count(html, "Size not provided"), "A missing or zero size is stated, never shown as 0.");
        Assert.IsFalse(html.Contains(" MB", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task DownloadableCopiesAreListedFirst()
    {
        var html = await RenderAsync(Response(
            Candidate("Waiting copy", requiresApproval: true, availability: "Conditional", cost: null),
            Candidate("Open copy", requiresApproval: true, availability: "Conditional", cost: null) with { CostState = "None" }));

        var open = html.IndexOf("Open copy", StringComparison.Ordinal);
        var waiting = html.IndexOf("Waiting copy", StringComparison.Ordinal);
        Assert.IsTrue(open >= 0 && open < waiting);
    }

    [TestMethod]
    public async Task AFailedSearchSaysWhetherItWillBeTriedAgainAndMarkupFromASourceIsNotRendered()
    {
        var html = await RenderAsync(new SupervisedSearchResponse(true,
        [
            new SupervisedFormatResponse(FormatId, "Ebook", true,
            [
                new SupervisedSourceResponse("a", "<img src=x onerror=alert(1)>", null, "The source could not be searched.",
                    null, true, [])
            ])
        ]));

        StringAssert.Contains(html, "The source could not be searched.");
        StringAssert.Contains(html, "It will not be tried again by itself.");
        Assert.IsFalse(html.Contains("<img", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task ASourceNotYetSearchedForThisRequestIsListedAndSaysSo()
    {
        var html = await RenderAsync(new SupervisedSearchResponse(
            true,
            [
                new SupervisedFormatResponse(FormatId, "Ebook", true,
                [
                    new SupervisedSourceResponse("example-source", "Example Source", DateTimeOffset.UtcNow, null, null, true, []),
                    new SupervisedSourceResponse("custom-scheme", "Second Source", null, null, null, true, [])
                ])
            ]));

        StringAssert.Contains(html, "Second Source");
        StringAssert.Contains(html, "Not searched yet. It is searched in the background.");
        Assert.AreEqual(1, Regex.Count(html, "Not searched yet"), "Only the source with no answer says so.");
    }

    [TestMethod]
    [DataRow(null, null, true)]
    [DataRow("AwaitingApproval", ProviderCopyRules.Open, true)]
    [DataRow("Failed", ProviderCopyRules.Open, true)]
    [DataRow("Withdrawn", ProviderCopyRules.Open, true)]
    [DataRow("ApprovedWaiting", ProviderCopyRules.AcknowledgeToStart, false)]
    [DataRow("Confirming", ProviderCopyRules.Closed, false)]
    [DataRow("Downloading", ProviderCopyRules.Closed, false)]
    public async Task TheAskToChooseWarningIsShownOnlyWhileNoCopyIsChosen(
        string? stage, string? alternatives, bool shown)
    {
        var response = new SupervisedSearchResponse(
            true, [new SupervisedFormatResponse(FormatId, "Ebook", true, [], HeldForAdministrator: true)]);
        ProviderCopyResponse[] copies = stage is null
            ? []
            : [new(Guid.NewGuid(), FormatId, "Ebook", "example-source", "Example Source", "items/1", Release: null,
                Stage: stage, ChipStatus: "Requested", ProgressCode: null, Label: stage, Explanation: "",
                Alternatives: alternatives!, CanCancel: false, CanRetryWithdrawal: false)];

        var html = await RenderAsync(response, copies);

        Assert.AreEqual(shown, html.Contains("Let the ordinary copy download", StringComparison.Ordinal), html);
    }

    [TestMethod]
    [DataRow(30, 20, 5, "Ratio 1.50 → 1.20 if counted.", false)]
    [DataRow(30, 20, 10, "Ratio 1.50 → 1.00 if counted.", false)]
    [DataRow(30, 20, 11, "Ratio 1.50 → 0.96 if counted.", true)]
    [DataRow(30, 0, 5, "Ratio Unlimited → 6.00 if counted.", false)]
    [DataRow(999, 0, 1000, "Ratio Unlimited → 0.99 if counted.", true)]
    public void ACopyThatCouldCountShowsTheRatioAfterwardsAndWarnsBelowOne(
        int uploaded, int downloaded, int size, string expected, bool warns)
    {
        var projection = RatioProjection.For(Account(new ProviderAccountFactsResponse(uploaded, downloaded)), size);

        Assert.AreEqual(expected, projection.Text);
        Assert.AreEqual(warns, projection.Warning is not null);
    }

    [TestMethod]
    public void MissingTotalsAreSaidToBeUnknownRatherThanGuessed()
    {
        var projection = RatioProjection.For(Account(new ProviderAccountFactsResponse(Ratio: 2)), 5);

        StringAssert.Contains(projection.Text, "unknown");
        Assert.IsNull(projection.Warning);
    }

    private static ProviderAccountResponse Account(ProviderAccountFactsResponse facts) =>
        new("acct-1", "Example account", [], 0, true, new ProviderAccountObservationResponse("Current"), facts, null);

    private static SupervisedSearchResponse Response(params SupervisedCandidateResponse[] candidates) =>
        new(true,
        [
            new SupervisedFormatResponse(FormatId, "Ebook", true,
            [
                new SupervisedSourceResponse("example-source", "Example Source", DateTimeOffset.UtcNow, null, null, true, candidates)
            ])
        ]);

    private static SupervisedCandidateResponse Candidate(
        string title, bool requiresApproval, string availability, string? cost, string? reason = null,
        string? release = "the-salt-orchard.epub", long? sizeBytes = 4096) =>
        new(title, title, "Corvin Hale", release, "epub", "en", sizeBytes, "StrictTitleAuthor", null,
            "https://source.example.test/items/1", "Example listing", requiresApproval, availability, reason,
            cost is null ? null : "Incurred", cost, null);

    private static int Occurrences(string html, string attribute) =>
        Regex.Count(html, $@"<button[^>]*\s{attribute}(\s|=|>)");

    /// <summary>Request/download buttons only; "Search again" is not an action on a copy.</summary>
    private static int ActionButtons(string html) =>
        Regex.Count(html, ">(Download|Download when available|Download this copy)</");

    /// <summary>The markup inside the blocked disclosure, or empty when there is none.</summary>
    private static string Blocked(string html) =>
        Regex.Match(html, "<details.*?</details>", RegexOptions.Singleline).Value;

    private static bool IsOpen(string html) => Regex.IsMatch(html, @"<details[^>]*\sopen[\s=>]");

    private static async Task<string> RenderAsync(
        SupervisedSearchResponse response, IReadOnlyList<ProviderCopyResponse>? copies = null)
    {
        var http = new HttpClient(new Handler(response)) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSingleton<IJSRuntime, NoJs>()
            .AddSingleton<NavigationManager, StubNavigation>()
            .AddSingleton(new SupervisedSearchApiClient(http, antiforgery))
            .AddSingleton(new MediaAssetsApiClient(http, antiforgery))
            .AddSingleton(new ExternalProviderApiClient(http, antiforgery))
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<SupervisedCopiesPanel>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["RequestId"] = Guid.NewGuid(), ["Copies"] = copies ?? [] })))
                .ToHtmlString());
    }

    private sealed class Handler(SupervisedSearchResponse response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response) });
    }

    private sealed class StubNavigation : NavigationManager
    {
        public StubNavigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }
}
