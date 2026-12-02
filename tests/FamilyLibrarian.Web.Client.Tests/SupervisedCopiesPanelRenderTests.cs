using System.Net;
using System.Net.Http.Json;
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
    public async Task ACopyIsShownWithTheSourcesOwnTermsAndABlockedOneCannotBeRequested()
    {
        var html = await RenderAsync(new SupervisedSearchResponse(true,
        [
            new SupervisedFormatResponse(FormatId, "Ebook", true,
            [
                new SupervisedSourceResponse("example-source", "Example Source", DateTimeOffset.UtcNow, null, null, true,
                [
                    Candidate("The Salt Orchard", requiresApproval: true, availability: "Conditional",
                        cost: "Counts against an allowance."),
                    Candidate("The Salt Orchard second copy", requiresApproval: false, availability: "Blocked", cost: null)
                ])
            ])
        ]));

        StringAssert.Contains(html, "Copies that need your approval");
        StringAssert.Contains(html, "Search again");
        StringAssert.Contains(html, "Example Source");
        StringAssert.Contains(html, "Request for approval");
        StringAssert.Contains(html, "Counts against an allowance.");
        StringAssert.Contains(html, "4 KB", "A small file is not shown as 0 MB.");
        StringAssert.Contains(html, "The source says this copy cannot be downloaded.");
        StringAssert.Contains(html, "rel=\"noopener noreferrer\"");
        // Only the blocked copy's button is disabled.
        Assert.AreEqual(1, Occurrences(html, "disabled"));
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

    private static SupervisedCandidateResponse Candidate(
        string title, bool requiresApproval, string availability, string? cost) =>
        new(title, title, "Corvin Hale", "the-salt-orchard.epub", "epub", "en", 4096, "StrictTitleAuthor", null,
            "https://source.example.test/items/1", "Example listing", requiresApproval, availability, null,
            cost is null ? null : "Incurred", cost, null);

    private static int Occurrences(string html, string attribute) =>
        System.Text.RegularExpressions.Regex.Count(html, $@"<button[^>]*\s{attribute}(\s|=|>)");

    private static async Task<string> RenderAsync(SupervisedSearchResponse response)
    {
        var http = new HttpClient(new Handler(response)) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSingleton<IJSRuntime, NoJs>()
            .AddSingleton<NavigationManager, StubNavigation>()
            .AddSingleton(new SupervisedSearchApiClient(http, antiforgery))
            .AddSingleton(new MediaAssetsApiClient(http, antiforgery))
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<SupervisedCopiesPanel>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["RequestId"] = Guid.NewGuid() }))).ToHtmlString());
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
