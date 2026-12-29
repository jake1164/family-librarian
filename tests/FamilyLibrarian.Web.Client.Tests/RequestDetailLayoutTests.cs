using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Catalog;
using Bunit;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Realtime;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Client.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Catalog;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Providers;
using FamilyLibrarian.Web.Client.Realtime;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// The administrator's request page (77-12 / FL-77-02): what needs a decision or an action comes first, the compact latest
/// outcome per source follows, and the detailed history and the live-search diagnostics are collapsed behind them.
/// </summary>
[TestClass]
public sealed class RequestDetailLayoutTests
{
    private static readonly Guid RequestId = Guid.NewGuid();
    private static readonly Guid Ebook = Guid.NewGuid();
    private static readonly Guid WorkId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OnlyAWrongCopyReportOffersToApproveTheReplacement(bool report)
    {
        replacementReport = report;
        try
        {
            await using var context = NewContext();

            var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));
            cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Provider history"));

            Assert.AreEqual(report, cut.Markup.Contains("Approve replacement", StringComparison.Ordinal));
        }
        finally
        {
            replacementReport = false;
        }
    }

    [TestMethod]
    public async Task DecisionsAndActionsComeFirstThenTheLatestOutcomesAndTheHistoryAndDiagnosticsAreCollapsedLast()
    {
        await using var context = NewContext();

        var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Provider history"));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Advanced diagnostics"));

        var markup = cut.Markup;
        string[] inOrder =
        [
            "Needs approval",                    // the request's own status and why it needs a person
            "Approve this copy",                 // the approval itself
            "Librarian candidate review",        // the candidate to review
            "Copies that need your approval",    // supervised copies
            "Where each source stands",          // latest outcome per source
            "Provider history",                  // the collapsed detail
            "Review action",
            "Files",
            "Librarian note",
            "Status timeline",
            "Advanced diagnostics"
        ];
        var positions = inOrder.Select(text => (text, index: markup.IndexOf(text, StringComparison.Ordinal))).ToArray();
        foreach (var (text, index) in positions)
        {
            Assert.IsGreaterThanOrEqualTo(0, index, $"'{text}' is on the page.");
        }

        // "Provider history" and "Review action" are both after the latest rows; everything that asks for a decision is before them.
        var latest = markup.IndexOf("Where each source stands", StringComparison.Ordinal);
        foreach (var decision in new[] { "Approve this copy", "Librarian candidate review", "Copies that need your approval" })
        {
            Assert.IsLessThan(latest, markup.IndexOf(decision, StringComparison.Ordinal), $"{decision} is above the latest outcomes.");
        }

        Assert.IsLessThan(markup.IndexOf("Review action", StringComparison.Ordinal), latest);
        Assert.IsLessThan(markup.IndexOf("Status timeline", StringComparison.Ordinal), markup.IndexOf("Provider history", StringComparison.Ordinal));
        Assert.IsLessThan(markup.IndexOf("Advanced diagnostics", StringComparison.Ordinal), markup.IndexOf("Status timeline", StringComparison.Ordinal));

        Assert.IsFalse(cut.Find("[data-provider-history-details]").HasAttribute("open"));
        var diagnostics = cut.Find("[data-advanced-diagnostics]");
        Assert.IsFalse(diagnostics.HasAttribute("open"));
        StringAssert.Contains(diagnostics.TextContent, "Run live search");
        Assert.IsNull(cut.Find("[data-provider-latest]").QuerySelector("button"), "The compact rows carry no debug control.");
        Assert.HasCount(1, cut.FindAll("[data-latest-row]"));
    }

    [TestMethod]
    public async Task TheRequestLinksBackToTheBookRecordSoWhatWasRequestedCanAlwaysBeReopened()
    {
        await using var context = NewContext();

        var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "The Hobbit"));

        var link = cut.Find("a.request-work-record");
        Assert.AreEqual($"works/{WorkId}", link.GetAttribute("href"));
        StringAssert.Contains(link.TextContent, "book record");
    }

    [TestMethod]
    public async Task AnAdministratorCanSendACorrectedTitleForTheRequestedBook()
    {
        renamedTo = null;
        await using var context = NewContext();
        var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));

        cut.WaitForElement("button.request-edit-title").Click();
        cut.Find(".request-title-field input").Input(" There and Back Again ");
        cut.Find("button.request-save-title").Click();

        cut.WaitForAssertion(() => Assert.AreEqual("There and Back Again", renamedTo));
    }

    private static string? renamedTo;

    // How the source search behind the Files section answers; unset, it is not found.
    private static Func<Task<HttpResponseMessage>>? sourceSearch;

    private const string Searching = "Searching sources for copies";

    private static HttpResponseMessage Options(bool incomplete) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new WorkFulfillmentOptionsResponse([], [], SourceSearchIncomplete: incomplete))
    };

    [TestMethod]
    public async Task ASlowSourceSearchIsShownAsRunningAndALiveReloadDoesNotStartItAgain()
    {
        var searches = 0;
        var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        sourceSearch = () =>
        {
            searches++;
            return answer.Task;
        };
        try
        {
            await using var context = NewContext();
            var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));
            cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, Searching));

            // Saving a title reloads the request the way a live update does.
            renamedTo = null;
            cut.WaitForElement("button.request-edit-title").Click();
            cut.Find(".request-title-field input").Input("There and Back Again");
            cut.Find("button.request-save-title").Click();
            cut.WaitForAssertion(() => Assert.AreEqual("There and Back Again", renamedTo));
            cut.WaitForAssertion(() => Assert.IsEmpty(cut.FindAll(".request-title-field")));

            Assert.AreEqual(1, searches);
            StringAssert.Contains(cut.Markup, Searching);

            answer.SetResult(Options(incomplete: false));
            cut.WaitForAssertion(() => Assert.DoesNotContain(Searching, cut.Markup));
            Assert.DoesNotContain("A source did not answer", cut.Markup);
            Assert.DoesNotContain("The source search did not finish", cut.Markup);
        }
        finally
        {
            sourceSearch = null;
        }
    }

    [TestMethod]
    [DataRow(true, "The source search did not finish")]
    [DataRow(false, "A source did not answer in time")]
    public async Task ASourceSearchThatDidNotAnswerIsSaidSo(bool requestFails, string message)
    {
        sourceSearch = () => requestFails
            ? throw new HttpRequestException("gateway timeout")
            : Task.FromResult(Options(incomplete: true));
        try
        {
            await using var context = NewContext();
            var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));

            cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, message));
            Assert.DoesNotContain(Searching, cut.Markup);
        }
        finally
        {
            sourceSearch = null;
        }
    }

    private static async Task<HttpResponseMessage> RenameAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        renamedTo = (await request.Content!.ReadFromJsonAsync<RenameWorkRequest>(cancellationToken))!.Title;
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    [TestMethod]
    public async Task AfterOneOfTwoFormatsIsRemovedOnlyTheOtherIsConfirmedAsRemovedByHand()
    {
        delivered = ["Ebook", "Audiobook"];
        replacements.Clear();
        try
        {
            await using var context = NewContext();
            var cut = context.Render<RequestDetail>(parameters => parameters.Add(p => p.RequestId, RequestId));
            cut.WaitForElement("button.request-wrong-copy").Click();
            for (var index = 0; index < 2; index++)
                cut.FindAll(".request-wrong-copy-confirm input")[index].Change(true);

            cut.Find("button.request-wrong-copy-remove").Click();

            cut.WaitForElement("button.request-removed-continue");
            StringAssert.Contains(cut.Markup, "The ebook copy was removed.");
            cut.Find("button.request-removed-continue").Click();
            cut.WaitForAssertion(() => Assert.HasCount(2, replacements));
            Assert.HasCount(2, replacements[0]);
            Assert.AreEqual(Audiobook, replacements[1].Single());
        }
        finally
        {
            delivered = null;
        }
    }

    private static readonly Guid Audiobook = Guid.NewGuid();

    // When set, the request's formats that are delivered; the first replacement takes the ebook out and then fails.
    private static string[]? delivered;
    private static readonly string[] PartlyRemoved = ["The ebook copy was removed. The audiobook copy could not be removed: refused."];
    private static readonly List<IReadOnlyList<Guid>> replacements = [];

    private static async Task<HttpResponseMessage> ReplaceCopyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadFromJsonAsync<ReplaceWrongCopyRequest>(cancellationToken);
        replacements.Add([.. body!.FormatIds!]);
        if (replacements.Count > 1) return new HttpResponseMessage(HttpStatusCode.NoContent);
        delivered = ["Audiobook"];
        return new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new
            {
                errors = new { request = PartlyRemoved },
                canConfirmRemoved = true
            })
        };
    }

    private static BunitContext NewContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("admin");
        var http = new HttpClient(new FakeServer()) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new AdminRequestsApiClient(http, antiforgery));
        context.Services.AddSingleton(new MediaAssetsApiClient(http, antiforgery));
        context.Services.AddSingleton(new CatalogApiClient(http, antiforgery));
        context.Services.AddSingleton(new CatalogAvailabilityApiClient(http, antiforgery));
        context.Services.AddSingleton(new ExternalProviderApiClient(http, antiforgery));
        context.Services.AddSingleton(new ProviderApprovalApiClient(http, antiforgery));
        context.Services.AddSingleton(new ProviderInteractionsApiClient(http, antiforgery));
        context.Services.AddSingleton(new SupervisedSearchApiClient(http, antiforgery));
        context.Services.AddSingleton(provider => new LiveUpdatesService(new NoConnection(),
            provider.GetRequiredService<AuthenticationStateProvider>(), NullLogger<LiveUpdatesService>.Instance));
        context.Render<MudBlazor.MudPopoverProvider>();
        return context;
    }

    private static bool replacementReport;

    private static AdminBookRequestResponse Request()
    {
        var attention = new FormatAttentionResponse(
            "AwaitingApproval", "Administrator", "Approval", "A copy is waiting for your approval.", "Needs approval", 1, 0, [], []);
        var format = new BookRequestFormatResponse(Ebook, "Ebook", "Requested", "AwaitingApproval", "Needs approval", null, attention);
        BookRequestFormatResponse[] formats = delivered is null
            ? [format]
            : [.. new[] { (Ebook, "Ebook"), (Audiobook, "Audiobook") }.Select(item => new BookRequestFormatResponse(
                item.Item1, item.Item2, delivered.Contains(item.Item2) ? "Available" : "Requested", "Available", "Available", null, null))];
        var request = new BookRequestResponse(
            RequestId, WorkId, "The Hobbit", ["J. R. R. Tolkien"], null, "NeedsReview", "Needs approval", true, formats,
            null, null, Now, Now, ["Cancelled"], 1,
            NeedsReview: new NeedsReviewResponse("PreferenceAmbiguity", [], "Several copies need a look."),
            RequiresManualFulfillment: replacementReport, VersionKind: replacementReport ? "Replacement" : null,
            VersionDetails: replacementReport ? "It is the Swedish edition." : null);
        return new AdminBookRequestResponse(
            request, "Reader", "reader@example.test", [new BookRequestStatusHistoryResponse(null, "PendingAcquisition", null, Now)],
            ReviewCandidates:
            [
                new AdminRequestReviewCandidateResponse(
                    Guid.NewGuid(), Ebook, "example-source", "copy-1", "The Hobbit", "J. R. R. Tolkien", "en", "EPUB", null)
            ]);
    }

    private static ProviderApprovalsResponse Approvals() => new(
        [
            new ProviderApprovalResponse(
                Guid.NewGuid(), Ebook, "Example Source", "awaiting-approval", "Needs approval", "offer-1", null,
                [new ProviderApprovalActionResponse("approve", "Approve this copy", false, null, null, [], null)],
                null, null, null, true, null, false)
        ], []);

    private sealed class FakeServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/fulfillment-options", StringComparison.Ordinal) && sourceSearch is not null) return sourceSearch();
            if (path.EndsWith("/replace-copy", StringComparison.Ordinal)) return ReplaceCopyAsync(request, cancellationToken);
            if (path.EndsWith("/title", StringComparison.Ordinal)) return RenameAsync(request, cancellationToken);
            object? body = path switch
            {
                _ when path.EndsWith("/provider-activity", StringComparison.Ordinal) => new ProviderActivityResponse(
                    [new ProviderLatestOutcomeResponse(Ebook, "Ebook", "example-source", "Example Source", "Normal", "NoMatch",
                        "Nothing eligible.", Now, Now, "NoneRecorded", null, 1)],
                    new ProviderHistoryResponse([], 0, 0, 1, 25, new ProviderHistoryOptionsResponse([], [], []))),
                _ when path.EndsWith("/search-variants", StringComparison.Ordinal) => Array.Empty<SearchVariantSummaryResponse>(),
                _ when path.EndsWith("/supervised-searches", StringComparison.Ordinal) => new SupervisedSearchResponse(
                    true, [new SupervisedFormatResponse(Ebook, "Ebook", true, [])]),
                _ when path.EndsWith("/approvals", StringComparison.Ordinal) => Approvals(),
                _ when path.Contains("/external-providers", StringComparison.Ordinal) => new[]
                {
                    new { id = Guid.NewGuid(), providerId = "example-source", displayName = "Example Source", baseUrl = "https://source.example", isEnabled = true }
                },
                _ when path.EndsWith($"/requests/{RequestId}", StringComparison.Ordinal) => Request(),
                _ => null
            };

            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType()) });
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
