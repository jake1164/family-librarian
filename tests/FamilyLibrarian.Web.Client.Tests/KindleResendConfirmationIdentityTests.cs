using System.Net;
using System.Net.Http.Json;
using System.Web;
using AngleSharp.Dom;
using Bunit;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Delivery;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Publishing;
using FamilyLibrarian.Web.Client.Realtime;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// An open "Confirm resend" belongs to the one Kindle attempt it was opened for. Changing the page, the filters or the live
/// results must never move it to whichever book now occupies the same row, and a replacement book needs its own Resend click.
/// </summary>
[TestClass]
public sealed class KindleResendConfirmationIdentityTests
{
    private const string ResendLabel = "Resend to Kindle";
    private const string ConfirmLabel = "Confirm resend";

    [TestMethod]
    public async Task ChangingHistoryPagesDoesNotCarryAnOpenConfirmationToTheBookAtTheSamePosition()
    {
        var bookA = Sent("Book A");
        var bookB = Sent("Book B");
        await using var context = NewContext(out var server);
        server.History = request => request["page"] == "2" ? History([bookB], 50, 2) : History([bookA], 50);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book A"));

        Press(cut, bookA, ResendLabel);
        Assert.IsTrue(HasConfirmation(cut, bookA), "The confirmation is open on the book it was opened for.");

        cut.FindAll("button").Single(button => button.GetAttribute("aria-label") == "Page 2" ||
            (button.TextContent.Trim() == "2" && button.ClassList.Contains("mud-pagination-item"))).Click();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book B"));

        Assert.IsFalse(HasConfirmation(cut, bookB), "Book B must not inherit Book A's confirmation.");
        Assert.IsNotNull(FindButton(cut, bookB, ResendLabel), "Book B offers its own Resend to Kindle.");
        Assert.IsEmpty(server.Posts, "Changing the page sends nothing.");

        Press(cut, bookB, ResendLabel);
        Press(cut, bookB, ConfirmLabel);
        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(server.Posts[0], $"delivery-attempts/{bookB.Id}/retry");
        StringAssert.Contains(server.Posts[0], "confirmPossibleDuplicate=True");
        Assert.AreEqual("test-token", server.Token);
    }

    [TestMethod]
    public async Task FilteringTheHistoryDoesNotCarryAnOpenConfirmationToTheBookAtTheSamePosition()
    {
        var bookA = Sent("Book A");
        var bookB = Sent("Book B");
        await using var context = NewContext(out var server);
        server.History = request => request["title"] == "B" ? History([bookB], 1) : History([bookA], 1);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book A"));
        Press(cut, bookA, ResendLabel);

        cut.Find("input[type='text']:not([readonly])").Input("B");
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book B"), TimeSpan.FromSeconds(3));

        Assert.IsFalse(HasConfirmation(cut, bookB));
        Assert.IsNotNull(FindButton(cut, bookB, ResendLabel));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task ALiveRefreshThatReplacesTheHistoryRowDoesNotCarryTheConfirmationOver()
    {
        var bookA = Sent("Book A");
        var bookB = Sent("Book B");
        await using var context = NewContext(out var server);
        IReadOnlyList<DeliveryAttemptResponse> shown = [bookA];
        server.History = _ => History(shown, shown.Count);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book A"));
        Press(cut, bookA, ResendLabel);

        shown = [bookB];
        await cut.InvokeAsync(() => context.Services.GetRequiredService<LiveUpdatesService>().RefreshAsync());
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book B"));

        Assert.IsFalse(HasConfirmation(cut, bookB));
        Assert.IsNotNull(FindButton(cut, bookB, ResendLabel));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task ARecordInsertedAboveInTheHistoryLeavesTheConfirmationOnItsOwnBook()
    {
        var bookA = Sent("Book A");
        var newer = Sent("Newer book");
        await using var context = NewContext(out var server);
        IReadOnlyList<DeliveryAttemptResponse> shown = [bookA];
        server.History = _ => History(shown, shown.Count);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book A"));
        Press(cut, bookA, ResendLabel);

        shown = [newer, bookA];
        await cut.InvokeAsync(() => context.Services.GetRequiredService<LiveUpdatesService>().RefreshAsync());
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Newer book"));

        Assert.IsFalse(HasConfirmation(cut, newer), "The new record at the top has not been asked to resend.");
        Assert.IsTrue(HasConfirmation(cut, bookA), "Book A keeps the confirmation it opened, wherever it now sits.");
        Press(cut, bookA, ConfirmLabel);
        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(server.Posts[0], $"delivery-attempts/{bookA.Id}/retry");
    }

    [TestMethod]
    public async Task ALiveRefreshThatReplacesACurrentWorkCardDoesNotCarryTheConfirmationOver()
    {
        var bookA = Unknown("Book A");
        var bookB = Unknown("Book B");
        await using var context = NewContext(out var server);
        server.Queue = new PublishingQueueResponse([], [], [bookA]);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book A"));
        Press(cut, bookA, ResendLabel);
        Assert.IsTrue(HasConfirmation(cut, bookA));

        server.Queue = new PublishingQueueResponse([], [], [bookB]);
        await cut.InvokeAsync(() => context.Services.GetRequiredService<LiveUpdatesService>().RefreshAsync());
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book B"));

        Assert.IsFalse(HasConfirmation(cut, bookB), "Book B must not inherit Book A's confirmation.");
        Assert.IsNotNull(FindButton(cut, bookB, ResendLabel));
        Assert.IsEmpty(server.Posts);

        Press(cut, bookB, ResendLabel);
        Press(cut, bookB, ConfirmLabel);
        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(server.Posts[0], $"delivery-attempts/{bookB.Id}/retry");
    }

    [TestMethod]
    public async Task ACurrentWorkCardInsertedAboveLeavesTheConfirmationOnItsOwnBook()
    {
        var bookA = Unknown("Book A");
        var newer = Unknown("Newer book");
        await using var context = NewContext(out var server);
        server.Queue = new PublishingQueueResponse([], [], [bookA]);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Book A"));
        Press(cut, bookA, ResendLabel);

        server.Queue = new PublishingQueueResponse([], [], [newer, bookA]);
        await cut.InvokeAsync(() => context.Services.GetRequiredService<LiveUpdatesService>().RefreshAsync());
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Newer book"));

        Assert.IsFalse(HasConfirmation(cut, newer));
        Assert.IsTrue(HasConfirmation(cut, bookA));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task TheCardItselfDropsAnOpenConfirmationWhenItIsHandedADifferentAttempt()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Render<MudBlazor.MudPopoverProvider>();
        var sent = new List<(Guid Id, bool Confirmed)>();
        var bookA = Unknown("Book A");
        var bookB = Unknown("Book B");
        var cut = context.Render<KindleAttemptCard>(parameters => parameters
            .Add(p => p.Attempt, bookA)
            .Add(p => p.Retry, (id, confirmed) => { sent.Add((id, confirmed)); return Task.FromResult(true); }));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == ResendLabel).Click();
        StringAssert.Contains(cut.Markup, ConfirmLabel);

        cut.Render(parameters => parameters.Add(p => p.Attempt, bookB));

        Assert.IsFalse(cut.Markup.Contains(ConfirmLabel, StringComparison.Ordinal), "A different attempt starts with no confirmation open.");
        cut.FindAll("button").Single(button => button.TextContent.Trim() == ResendLabel).Click();
        cut.FindAll("button").Single(button => button.TextContent.Trim() == ConfirmLabel).Click();
        Assert.HasCount(1, sent);
        Assert.AreEqual((bookB.Id, true), sent[0], "Only the attempt shown when the resend was confirmed is sent.");
    }

    private static void Press(IRenderedComponent<LibraryPublishing> cut, DeliveryAttemptResponse attempt, string text) =>
        (FindButton(cut, attempt, text) ?? throw new AssertFailedException($"No '{text}' button on the card for {attempt.WorkTitle}.")).Click();

    private static IElement? FindButton(IRenderedComponent<LibraryPublishing> cut, DeliveryAttemptResponse attempt, string text) =>
        cut.Find($"[data-attempt-id='{attempt.Id}']").QuerySelectorAll("button").SingleOrDefault(button => button.TextContent.Trim() == text);

    private static bool HasConfirmation(IRenderedComponent<LibraryPublishing> cut, DeliveryAttemptResponse attempt) =>
        FindButton(cut, attempt, ConfirmLabel) is not null;

    private static PublishingHistoryResponse History(IReadOnlyList<DeliveryAttemptResponse> attempts, int total, int page = 1) =>
        new([.. attempts.Select(attempt => new PublishingHistoryItemResponse("Kindle", null, null, attempt, [attempt]))], total, page, 25);

    // A send CWA accepted whose arrival is unconfirmed: finished work, so it is in the history, and it needs a confirmed resend.
    private static DeliveryAttemptResponse Sent(string title) => Attempt(title, "Submitted");

    // An unknown outcome is unresolved work, so it is listed in the current work.
    private static DeliveryAttemptResponse Unknown(string title) => Attempt(title, "SubmissionUnknown");

    private static DeliveryAttemptResponse Attempt(string title, string status) =>
        new(Guid.NewGuid(), null, null, title, "Reader", "reader@example.test", "42", status, 3, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Guid.NewGuid(), "Unconfirmed", null,
            true, true, null, false, false, "cwa", "epub", false, DateTimeOffset.UtcNow, "reader@kindle.com", true);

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
        context.Render<MudBlazor.MudPopoverProvider>();
        server = fake;
        return context;
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public PublishingQueueResponse Queue { get; set; } = new([], [], []);

        public Func<System.Collections.Specialized.NameValueCollection, PublishingHistoryResponse> History { get; set; } =
            _ => new PublishingHistoryResponse([], 0, 1, 25);

        public List<string> Posts { get; } = [];

        public string? Token { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add(request.RequestUri!.PathAndQuery);
                Token = request.Headers.GetValues(AntiforgeryTokenProvider.HeaderName).Single();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/antiforgery/token", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "test-token" }) });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/history", StringComparison.Ordinal))
            {
                var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(History(query)) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Queue) });
        }
    }

    private sealed class NoConnection : ILiveUpdatesConnection
    {
        public event Action<FamilyLibrarian.Contracts.Realtime.LiveUpdateTopics>? Changed { add { } remove { } }

        public event Action? Closed { add { } remove { } }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
