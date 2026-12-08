using System.Net;
using System.Net.Http.Json;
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
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// What an administrator can do about an Audiobookshelf delivery (77-10): <b>Retry publishing</b> for a failure that sent
/// nothing, <b>Recheck</b> for one waiting on the library or held for review, an explicit confirmation before any possible
/// duplicate, and a real link to the delivered item.
/// </summary>
[TestClass]
public sealed class AudiobookshelfDeliveryActionsTests
{
    [TestMethod]
    public async Task AFailedDeliveryOffersRetryPublishingAndNotRecheck()
    {
        await using var context = NewContext("Failed", "Audiobookshelf refused the upload (HTTP 403).", out var server);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Retry publishing"));

        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Recheck"));
        StringAssert.Contains(cut.Markup, "Audiobookshelf refused the upload (HTTP 403).");
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Retry publishing").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.EndsWith(server.Posts[0], "/recheck?confirmPossibleDuplicate=false");
    }

    [TestMethod]
    public async Task ADeliveryWaitingForTheLibraryOffersRecheckNeverRetryPublishing()
    {
        await using var context = NewContext("Verifying", null, out var server);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Recheck"));

        Assert.IsFalse(cut.Markup.Contains("Retry publishing", StringComparison.Ordinal));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Recheck").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.EndsWith(server.Posts[0], "/recheck?confirmPossibleDuplicate=false");
    }

    [TestMethod]
    public async Task AHeldDeliveryRechecksFirstAndUploadsAgainOnlyAfterAnExplicitConfirmation()
    {
        await using var context = NewContext("NeedsReview", "It is not known whether the upload arrived.", out var server);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Needs review"));

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Retry publishing…").Click();
        Assert.AreEqual(0, server.Posts.Count, "Opening the warning sends nothing.");
        StringAssert.Contains(cut.Markup, "Audiobookshelf may already have this audiobook.");
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel").Click();
        Assert.AreEqual(0, server.Posts.Count);

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Retry publishing…").Click();
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Upload again if not found").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.EndsWith(server.Posts[0], "/recheck?confirmPossibleDuplicate=true");
    }

    [TestMethod]
    public async Task AHeldDeliveryIsAmberAndItsPlainRecheckNeverConfirmsADuplicate()
    {
        await using var context = NewContext("NeedsReview", "held", out var server);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Needs review"));

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Recheck").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.EndsWith(server.Posts[0], "/recheck?confirmPossibleDuplicate=false");
        StringAssert.Contains(cut.Markup, "mud-chip-color-warning");
    }

    [TestMethod]
    public async Task LinkingAnExistingItemRequiresConfirmationForTheIdBeingSent()
    {
        await using var context = NewContext("NeedsReview", "held", out var server);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Link existing audiobook"));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Link existing audiobook").Click();

        cut.Find("input[maxlength='128']").Input("li_first");
        cut.FindAll("input[type='checkbox']").Single().Change(true);
        Assert.IsFalse(cut.FindAll("button").Single(button => button.TextContent.Trim() == "Verify and link").HasAttribute("disabled"));
        cut.Find("input[maxlength='128']").Input("li_second");
        Assert.IsTrue(cut.FindAll("button").Single(button => button.TextContent.Trim() == "Verify and link").HasAttribute("disabled"));
        Assert.IsEmpty(server.Posts);

        cut.FindAll("input[type='checkbox']").Single().Change(true);
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Verify and link").Click();

        cut.WaitForAssertion(() => Assert.AreEqual(new LinkAudiobookshelfItemRequest("li_second", true), server.LinkedItem));
        Assert.HasCount(1, server.Posts);
        StringAssert.EndsWith(server.Posts[0], "/link-existing");
    }

    [TestMethod]
    public async Task ADeliveredItemLinksToTheConfiguredAddressIncludingItsBasePath()
    {
        await using var context = NewContext(
            "Delivered", null, out _, itemId: "li_abc", itemUrl: "https://media.example.test/audiobookshelf/item/li_abc");
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Open in Audiobookshelf"));

        var link = cut.FindAll("a").Single(anchor => anchor.TextContent.Contains("Open in Audiobookshelf", StringComparison.Ordinal));
        Assert.AreEqual("https://media.example.test/audiobookshelf/item/li_abc", link.GetAttribute("href"));
        Assert.AreEqual("_blank", link.GetAttribute("target"));
        StringAssert.Contains(link.GetAttribute("rel"), "noopener");
        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Contains("Retry", StringComparison.Ordinal) ||
            button.TextContent.Contains("Recheck", StringComparison.Ordinal)), "A delivered item has nothing to retry or recheck.");
    }

    [TestMethod]
    public async Task ADeliveredItemWithoutAnAddressStillShowsItsIdAsPlainText()
    {
        await using var context = NewContext("Delivered", null, out _, itemId: "li_abc", itemUrl: null);
        var cut = context.Render<LibraryPublishing>();

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Audiobookshelf item li_abc"));
        Assert.IsFalse(cut.Markup.Contains("Open in Audiobookshelf", StringComparison.Ordinal));
    }

    private static BunitContext NewContext(
        string status, string? failure, out FakeServer server, string? itemId = null, string? itemUrl = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("admin");
        var fake = new FakeServer(status, failure, itemId, itemUrl);
        var http = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new LibraryPublishingApiClient(http, new AntiforgeryTokenProvider(http)));
        context.Services.AddSingleton(provider => new LiveUpdatesService(new NoConnection(),
            provider.GetRequiredService<AuthenticationStateProvider>(), NullLogger<LiveUpdatesService>.Instance));
        server = fake;
        return context;
    }

    private sealed class FakeServer(string status, string? failure, string? itemId, string? itemUrl) : HttpMessageHandler
    {
        public List<string> Posts { get; } = [];
        public LinkAudiobookshelfItemRequest? LinkedItem { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add(request.RequestUri!.PathAndQuery);
                if (request.RequestUri.AbsolutePath.EndsWith("/link-existing", StringComparison.Ordinal))
                    return RecordLinkAsync(request, cancellationToken);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/antiforgery/token", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "test-token" }) });
            }

            var delivery = new AudiobookshelfDeliveryResponse(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "The Hobbit", "hobbit.m4b", status, itemId, failure,
                DateTimeOffset.UtcNow, null, itemUrl);
            // A delivered item is finished, so it is in the history; everything else is current work.
            var finished = status == "Delivered";
            if (request.RequestUri!.AbsolutePath.EndsWith("/history", StringComparison.Ordinal))
            {
                IReadOnlyList<PublishingHistoryItemResponse> items = finished
                    ? [new PublishingHistoryItemResponse("Audiobookshelf", null, delivery, null, [])]
                    : [];
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PublishingHistoryResponse(items, items.Count, 1, 25))
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PublishingQueueResponse([], finished ? [] : [delivery], []))
            });
        }
        private async Task<HttpResponseMessage> RecordLinkAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LinkedItem = await request.Content!.ReadFromJsonAsync<LinkAudiobookshelfItemRequest>(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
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
