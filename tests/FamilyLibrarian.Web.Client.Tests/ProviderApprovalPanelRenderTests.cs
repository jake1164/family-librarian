using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Web.Client.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Pages.Admin;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>What an administrator is shown when a source offers to let a copy be approved.</summary>
[TestClass]
public sealed class ProviderApprovalPanelRenderTests
{
    private static readonly string[] SourceWarnings = ["Account limits are not checked by this software."];

    [TestMethod]
    public async Task NothingIsShownWhenThereIsNothingToApproveOrRecall()
    {
        var html = await RenderAsync(new ProviderApprovalsResponse([], []));

        Assert.IsTrue(string.IsNullOrWhiteSpace(html), html);
    }

    [TestMethod]
    public async Task EveryChoiceHasItsOwnButtonAndNothingIsChosenOrTickedForTheAdministrator()
    {
        var html = await RenderAsync(new ProviderApprovalsResponse([Offer()], []));

        StringAssert.Contains(html, "Approve when eligible");
        StringAssert.Contains(html, "Download now and count it");
        StringAssert.Contains(html, "Counts up to 1.2 GB.");
        StringAssert.Contains(html, "Waits until nothing is counted.");
        StringAssert.Contains(html, SourceWarnings[0]);
        StringAssert.Contains(html, "I accept that up to 1.2 GB may count against my allowance.");
        StringAssert.Contains(html, "I have checked that my account can take this download now.");
        // The confirmation and the one statement are separate checkboxes, and neither is ticked.
        Assert.AreEqual(2, Regex.Count(html, @"type=""checkbox"""));
        Assert.IsFalse(Regex.IsMatch(html, @"type=""checkbox""[^>]*\schecked"), "Nothing is preselected.");
        // So neither choice can be sent yet.
        Assert.AreEqual(2, Regex.Count(html, @"<button[^>]*\sdisabled"));
        StringAssert.Contains(html, "rel=\"noopener noreferrer\"");
        StringAssert.Contains(html, "Open the item page");
        StringAssert.Contains(html, "Cancel this copy");
    }

    [TestMethod]
    public async Task TheSourcesWordsAreShownAsTextAndNeverAsMarkup()
    {
        var offer = Offer() with
        {
            Message = "<img src=x onerror=alert(1)>",
            Actions = [Action("a<script>", "<b>Bold</b>", false, null, null)]
        };

        var html = await RenderAsync(new ProviderApprovalsResponse([offer], []));

        Assert.IsFalse(html.Contains("<img", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(html.Contains("<script", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(html.Contains("<b>Bold", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(html, "&lt;b&gt;Bold&lt;/b&gt;");
    }

    [TestMethod]
    public async Task ACostThatIsNotStatedIsSaidSoRatherThanLeftBlank()
    {
        var offer = Offer() with
        {
            Actions =
            [
                Action("1", "No state", false, null, null),
                Action("2", "Said none", false, "None", null),
                Action("3", "Said unknown", true, "Unknown", null)
            ]
        };

        var html = await RenderAsync(new ProviderApprovalsResponse([offer], []));

        StringAssert.Contains(html, "The source did not state the cost.");
        StringAssert.Contains(html, "The source states no cost.");
        Assert.AreEqual(2, Regex.Count(html, "The source did not state the cost."), "Unknown is never read as free.");
    }

    [TestMethod]
    public async Task WhenApprovalIsNotPossibleTheReasonIsGivenAndNothingCanBeSent()
    {
        var offer = Offer() with { CanApprove = false, CannotApproveReason = "The acquisition queue is paused. Resume it before approving." };

        var html = await RenderAsync(new ProviderApprovalsResponse([offer], []));

        StringAssert.Contains(html, "The acquisition queue is paused. Resume it before approving.");
        Assert.AreEqual(2, Regex.Count(html, @"<button[^>]*\sdisabled"));
        Assert.IsTrue(Regex.IsMatch(html, @"type=""checkbox""[^>]*\sdisabled|disabled[^>]*type=""checkbox"""), html);
    }

    [TestMethod]
    [DataRow("javascript:alert(1)")]
    [DataRow("https://source.example.test/item?download=1")]
    [DataRow("https://user:pass@source.example.test/item")]
    [DataRow("https://source.example.test/item#part")]
    public async Task ALinkThatBreaksTheRulesIsNotShown(string url)
    {
        var offer = Offer() with { Link = new ProviderApprovalLinkResponse(url, "Open it") };

        var html = await RenderAsync(new ProviderApprovalsResponse([offer], []));

        Assert.IsFalse(html.Contains("Open it", StringComparison.Ordinal), html);
        Assert.IsFalse(html.Contains("javascript:", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task AnApprovalThatHasBeenGivenShowsItsStateAndTheRecordOfWhatWasChosen()
    {
        var offer = Offer() with
        {
            OfferId = null,
            Actions = [],
            Authorization = new ProviderApprovalAuthorizationResponse(
                "Active", "when-free", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1))
        };
        var history = new ProviderApprovalEventResponse(
            offer.JobId, DateTimeOffset.UtcNow, "approved", "source-interface", "when-free", false, true,
            "Waits until nothing is counted.", SourceWarnings, null, "Done there.");

        var html = await RenderAsync(new ProviderApprovalsResponse([offer], [history]));

        StringAssert.Contains(html, "Approved. The source has not yet handed it on.");
        StringAssert.Contains(html, "approved");
        StringAssert.Contains(html, "from source-interface");
        StringAssert.Contains(html, "statement accepted");
        StringAssert.Contains(html, "shown: Waits until nothing is counted.");
        StringAssert.Contains(html, "Done there.");
        Assert.AreEqual(0, Regex.Count(html, @"type=""checkbox"""), "Nothing is left to choose.");
    }

    [TestMethod]
    public async Task OnlyAnApprovalThatIsInForceShowsWhenItEnds()
    {
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        var ended = Offer() with
        {
            Authorization = new ProviderApprovalAuthorizationResponse("Ended", "when-free", false, DateTimeOffset.UtcNow, expires)
        };
        var active = ended with { Authorization = ended.Authorization! with { State = "Active" } };

        var endedHtml = await RenderAsync(new ProviderApprovalsResponse([ended], []));
        var activeHtml = await RenderAsync(new ProviderApprovalsResponse([active], []));

        StringAssert.Contains(endedHtml, "The approval has ended.");
        Assert.IsFalse(endedHtml.Contains("Until", StringComparison.Ordinal), "An ended approval has no expiry to show.");
        StringAssert.Contains(activeHtml, "Until");
    }

    [TestMethod]
    public async Task ASourceThatCannotBeReachedIsSaidToBeSo()
    {
        var offer = Offer() with
        {
            Unreachable = true, CanApprove = false, CannotApproveReason = "The source cannot be reached right now.",
            Actions = [], OfferId = null
        };

        var html = await RenderAsync(new ProviderApprovalsResponse([offer], []));

        StringAssert.Contains(html, "The source cannot be reached right now.");
    }

    private static ProviderApprovalResponse Offer() => new(
        Guid.NewGuid(), Guid.NewGuid(), "Example Source", "awaiting-approval", "Choose how this copy may be downloaded.",
        "offer-1", "I have checked that my account can take this download now.",
        [
            Action("when-free", "Approve when eligible", false, "Incurred", "Waits until nothing is counted."),
            new ProviderApprovalActionResponse(
                "allow-cost", "Download now and count it", true, "Incurred", "Counts up to 1.2 GB.", SourceWarnings,
                "I accept that up to 1.2 GB may count against my allowance.")
        ],
        new ProviderApprovalLinkResponse("https://source.example.test/items/abc", "Open the item page"),
        null, null, null, true, null, false);

    private static ProviderApprovalActionResponse Action(
        string id, string label, bool allowsCost, string? state, string? summary) =>
        new(id, label, allowsCost, state, summary, [], null);

    private static async Task<string> RenderAsync(ProviderApprovalsResponse response)
    {
        var http = new HttpClient(new Handler(response)) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSingleton<IJSRuntime, NoJs>()
            .AddSingleton<NavigationManager, StubNavigation>()
            .AddSingleton(new ProviderApprovalApiClient(http, antiforgery))
            .AddSingleton(new ProviderInteractionsApiClient(http, antiforgery))
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ProviderApprovalPanel>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["RequestId"] = Guid.NewGuid() }))).ToHtmlString());
    }

    private sealed class Handler(ProviderApprovalsResponse response) : HttpMessageHandler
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
