// One-shot expected-value arrays in assertions are clearer inline than as static fields; CA1861 targets repeated calls.
#pragma warning disable CA1861
using System.Net;
using System.Net.Http.Json;
using System.Web;
using Bunit;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Contracts.Realtime;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Publishing;
using FamilyLibrarian.Web.Client.Realtime;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// The Publishing activity page's current work and history (77-12 / FL-77-02): unresolved work is listed first and in full,
/// finished publishing is a separate newest-first history that is filtered and paged by the host, defaulting to 25 per page
/// with 25/50/100 choices, and neither affects the other.
/// </summary>
[TestClass]
public sealed class PublishingHistoryPanelTests
{
    [TestMethod]
    public async Task FailedAndHeldWorkIsListedAboveTheHistoryAndTheHistoryNeverHidesIt()
    {
        await using var context = NewContext(out var server);
        server.Queue = new PublishingQueueResponse(
            [Import("Broken import", "Failed")],
            [Delivery("Failed upload", "Failed"), Delivery("Held upload", "NeedsReview")],
            []);
        server.History = _ => Page(History(60), 60, 1);

        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Publishing history"));

        StringAssert.Contains(cut.Markup, "3 items are waiting, failed or held for review.");
        foreach (var title in new[] { "Broken import", "Failed upload", "Held upload" })
        {
            StringAssert.Contains(cut.Markup, title);
        }

        Assert.IsLessThan(cut.Markup.IndexOf("Publishing history", StringComparison.Ordinal),
            cut.Markup.IndexOf("Failed upload", StringComparison.Ordinal), "Current work comes first.");
        Assert.IsLessThan(cut.Markup.IndexOf("Publishing history", StringComparison.Ordinal),
            cut.Markup.IndexOf("Held upload", StringComparison.Ordinal));
        Assert.IsTrue(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Retry publishing"));
        Assert.IsTrue(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Recheck"));
    }

    [TestMethod]
    public async Task TheHistoryStartsAtTheFirstPageOf25WithItsCountAndKeepsCurrentWorkOutOfIt()
    {
        await using var context = NewContext(out var server);
        server.History = _ => Page(History(25), 60, 1);

        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 1–25 of 60 records."));

        var first = server.HistoryRequests[0];
        Assert.AreEqual("1", first["page"]);
        Assert.AreEqual("25", first["pageSize"]);
        Assert.IsNull(first["destination"]);
        Assert.IsNull(first["status"]);
        Assert.IsNull(first["title"]);
        StringAssert.Contains(cut.Markup, "Nothing is waiting, failed or held for review.");
        Assert.HasCount(25, cut.FindAll("[data-history-destination]"));
        Assert.IsNotNull(cut.Find("nav[aria-label='Publishing history pages'], [aria-label='Publishing history pages']"));
    }

    [TestMethod]
    public async Task APageOfNoMoreThanOnePageOffersNoPager()
    {
        await using var context = NewContext(out var server);
        server.History = _ => Page(History(3), 3, 1);

        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 1–3 of 3 records."));

        Assert.IsFalse(cut.Markup.Contains("Publishing history pages", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ChoosingAnotherPageAsksTheHostForThatPage()
    {
        await using var context = NewContext(out var server);
        server.History = request => Page(History(25), 60, int.Parse(request["page"]!, System.Globalization.CultureInfo.InvariantCulture));

        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 1–25 of 60 records."));

        cut.FindAll("button").Single(button => button.GetAttribute("aria-label") == "Page 2" ||
            (button.TextContent.Trim() == "2" && button.ClassList.Contains("mud-pagination-item"))).Click();

        cut.WaitForAssertion(() => Assert.AreEqual("2", server.HistoryRequests[^1]["page"]));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 26–50 of 60 records."));
    }

    [TestMethod]
    public async Task ThePageShownIsThePageTheHostReturnedWhenTheRequestedOneIsPastTheEnd()
    {
        await using var context = NewContext(out var server);
        server.History = _ => Page(History(5), 30, 2);

        var cut = context.Render<LibraryPublishing>();

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 26–30 of 30 records."));
    }

    [TestMethod]
    public async Task PageSizeOffersTwentyFiveFiftyAndOneHundredAndRestartsAtThePageOne()
    {
        await using var context = NewContext(out var server);
        server.History = request => Page(History(5), 120,
            int.Parse(request["page"]!, System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(request["pageSize"]!, System.Globalization.CultureInfo.InvariantCulture));
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "of 120 records."));

        OpenSelect(cut, "Per page");
        var options = server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray();
        CollectionAssert.AreEqual(new[] { "25", "50", "100" }, options);
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "50").Click();

        cut.WaitForAssertion(() => Assert.AreEqual("50", server.HistoryRequests[^1]["pageSize"]));
        Assert.AreEqual("1", server.HistoryRequests[^1]["page"]);
    }

    [TestMethod]
    public async Task DestinationFilterNarrowsTheStatusChoicesAndDropsAStatusItCannotHave()
    {
        await using var context = NewContext(out var server);
        server.History = _ => Page(History(2), 2, 1);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 1–2 of 2 records."));

        OpenSelect(cut, "Status");
        CollectionAssert.AreEqual(
            new[] { "Any status", "Available (CWA)", "Delivered (Audiobookshelf)", "Received (Kindle)", "Sent — receipt unconfirmed (Kindle)", "Cancelled (Kindle)" },
            server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray());
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Received (Kindle)").Click();
        cut.WaitForAssertion(() => Assert.AreEqual("Received", server.HistoryRequests[^1]["status"]));

        OpenSelect(cut, "Destination");
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Audiobooks → Audiobookshelf").Click();

        cut.WaitForAssertion(() => Assert.AreEqual("Audiobookshelf", server.HistoryRequests[^1]["destination"]));
        Assert.IsNull(server.HistoryRequests[^1]["status"], "Received never occurs on Audiobookshelf, so it is dropped rather than left filtering.");
        Assert.AreEqual("1", server.HistoryRequests[^1]["page"]);
        OpenSelect(cut, "Status");
        CollectionAssert.AreEqual(
            new[] { "Any status", "Delivered" }, server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray());
    }

    [TestMethod]
    public async Task TypingATitleFiltersAfterAPauseFromThePageOneAndEscapesWhatWasTyped()
    {
        await using var context = NewContext(out var server);
        server.History = _ => Page(History(2), 2, 1);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 1–2 of 2 records."));

        cut.Find("input[type='text']:not([readonly])").Input("War & Peace 100%");

        cut.WaitForAssertion(() => Assert.AreEqual("War & Peace 100%", server.HistoryRequests[^1]["title"]), TimeSpan.FromSeconds(3));
        Assert.AreEqual("1", server.HistoryRequests[^1]["page"]);
        StringAssert.Contains(server.RawHistoryQueries[^1], "title=War%20%26%20Peace%20100%25");
    }

    [TestMethod]
    public async Task ANoMatchSaysFailedOrWaitingItemsAreListedAboveNotInTheHistory()
    {
        await using var context = NewContext(out var server);
        server.History = request => request["title"] is null ? Page(History(2), 2, 1) : Page([], 0, 1);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Showing 1–2 of 2 records."));

        cut.Find("input[type='text']:not([readonly])").Input("nothing like this");

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Nothing in the history matches these filters."), TimeSpan.FromSeconds(3));
        StringAssert.Contains(cut.Markup, "Failed or waiting items are not part of the history; they are listed above.");
        StringAssert.Contains(cut.Markup, "No finished publishing matches these filters.");
    }

    [TestMethod]
    public async Task AnEmptyHistoryIsSaidPlainlyAndAFailedLoadDoesNotTakeTheCurrentWorkWithIt()
    {
        await using var context = NewContext(out var server);
        server.Queue = new PublishingQueueResponse([], [Delivery("Failed upload", "Failed")], []);
        server.History = _ => Page([], 0, 1);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Nothing has finished publishing yet."));
        StringAssert.Contains(cut.Markup, "Failed upload");

        await using var failing = NewContext(out var failingServer);
        failingServer.Queue = new PublishingQueueResponse([], [Delivery("Failed upload", "Failed")], []);
        failingServer.History = _ => throw new HttpRequestException("history is down");
        var failed = failing.Render<LibraryPublishing>();

        failed.WaitForAssertion(() => StringAssert.Contains(failed.Markup, "We could not load the publishing history."));
        StringAssert.Contains(failed.Markup, "Failed upload");
        Assert.IsTrue(failed.FindAll("button").Any(button => button.TextContent.Trim() == "Retry publishing"));
    }

    [TestMethod]
    public async Task HistoryRowsKeepTheirLinksAndNeverOfferRetryOrRecheck()
    {
        await using var context = NewContext(out var server);
        var delivered = Delivery("Dune", "Delivered", itemUrl: "https://media.example.test/audiobookshelf/item/li_1");
        var import = Import("Emma", "Available");
        server.History = _ => Page(
        [
            new PublishingHistoryItemResponse("Audiobookshelf", null, delivered, null, []),
            new PublishingHistoryItemResponse("Cwa", import, null, null, [])
        ], 2, 1);

        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Open in Audiobookshelf"));

        Assert.AreEqual("https://media.example.test/audiobookshelf/item/li_1",
            cut.FindAll("a").Single(anchor => anchor.TextContent.Contains("Open in Audiobookshelf", StringComparison.Ordinal)).GetAttribute("href"));
        Assert.IsTrue(cut.FindAll("a").Any(anchor => anchor.GetAttribute("href")?.EndsWith($"admin/requests/{delivered.RequestId}", StringComparison.Ordinal) == true));
        StringAssert.Contains(cut.Markup, "CWA book id 42");
        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Contains("Retry", StringComparison.Ordinal) ||
            button.TextContent.Contains("Recheck", StringComparison.Ordinal)));
    }

    private static void OpenSelect(IRenderedComponent<LibraryPublishing> cut, string label)
    {
        cut.Find($"[role='combobox'][aria-label='{label}']").MouseDown();
    }

    private static PublishingHistoryResponse Page(
        IReadOnlyList<PublishingHistoryItemResponse> items, int total, int page, int pageSize = 25) => new(items, total, page, pageSize);

    private static PublishingHistoryItemResponse[] History(int count) =>
        [.. Enumerable.Range(0, count).Select(index => new PublishingHistoryItemResponse(
            "Cwa", Import($"Book {index}", "Available"), null, null, []))];

    private static LibraryImportResponse Import(string title, string status) => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), title, "book.epub", status, "42", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static AudiobookshelfDeliveryResponse Delivery(string title, string status, string? itemUrl = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), title, "book.m4b", status, status == "Delivered" ? "li_1" : null,
        status == "Delivered" ? null : "It did not arrive.", DateTimeOffset.UtcNow, null, itemUrl);

    private static BunitContext NewContext(out FakeServer server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("admin");
        var fake = new FakeServer();
        var http = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new LibraryPublishingApiClient(http, new AntiforgeryTokenProvider(http)));
        context.Services.AddSingleton(provider => new LiveUpdatesService(new NoConnection(),
            provider.GetRequiredService<AuthenticationStateProvider>(), NullLogger<LiveUpdatesService>.Instance));
        fake.Popovers = context.Render<MudPopoverProvider>();
        server = fake;
        return context;
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public IRenderedComponent<MudPopoverProvider> Popovers { get; set; } = null!;

        public PublishingQueueResponse Queue { get; set; } = new([], [], []);

        public Func<System.Collections.Specialized.NameValueCollection, PublishingHistoryResponse> History { get; set; } =
            _ => new PublishingHistoryResponse([], 0, 1, 25);

        public List<System.Collections.Specialized.NameValueCollection> HistoryRequests { get; } = [];

        public List<string> RawHistoryQueries { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/antiforgery/token", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "test-token" }) });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/history", StringComparison.Ordinal))
            {
                var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
                HistoryRequests.Add(query);
                RawHistoryQueries.Add(request.RequestUri.Query);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(History(query)) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Queue) });
        }
    }

    private sealed class NoConnection : ILiveUpdatesConnection
    {
        public event Action<LiveUpdateTopics>? Changed { add { } remove { } }

        public event Action? Closed { add { } remove { } }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
