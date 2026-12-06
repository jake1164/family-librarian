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

[TestClass]
public sealed class KindleAdminResendTests
{
    [TestMethod]
    [DataRow("Submitted")]
    [DataRow("SubmissionUnknown")]
    public async Task ResendWaitsForExplicitConfirmationAndCancelSendsNothing(string status)
    {
        await using var context = NewContext(status, out var server);
        var cut = context.Render<LibraryPublishing>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Resend to Kindle"));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Resend to Kindle").Click();
        Assert.AreEqual(0, server.Posts.Count);
        StringAssert.Contains(cut.Markup, "may create a duplicate");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Cancel").Click();
        Assert.AreEqual(0, server.Posts.Count);
        Assert.IsFalse(cut.Markup.Contains("Confirm resend", StringComparison.Ordinal));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Resend to Kindle").Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Confirm resend").Click();
        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(server.Posts[0], "confirmPossibleDuplicate=True");
        Assert.AreEqual("test-token", server.Token);
        cut.WaitForAssertion(() => Assert.IsTrue(server.QueueReads >= 2 && server.HistoryReads >= 2, "A resend reads the current work and the history again."));
    }

    private static BunitContext NewContext(string status, out FakeServer server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("admin");
        var fake = new FakeServer(status);
        var http = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new LibraryPublishingApiClient(http, new AntiforgeryTokenProvider(http)));
        context.Services.AddSingleton(provider => new LiveUpdatesService(new NoConnection(),
            provider.GetRequiredService<AuthenticationStateProvider>(), NullLogger<LiveUpdatesService>.Instance));
        server = fake;
        return context;
    }

    private sealed class FakeServer(string status) : HttpMessageHandler
    {
        public List<string> Posts { get; } = [];
        public string? Token { get; private set; }
        public int QueueReads { get; private set; }
        public int HistoryReads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add(request.RequestUri!.PathAndQuery);
                Token = request.Headers.GetValues(AntiforgeryTokenProvider.HeaderName).Single();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (request.RequestUri!.AbsolutePath.EndsWith("/antiforgery/token", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "test-token" }) });
            var isHistory = request.RequestUri!.AbsolutePath.EndsWith("/history", StringComparison.Ordinal);
            if (!isHistory) QueueReads++; else HistoryReads++;
            var attempt = new DeliveryAttemptResponse(Guid.NewGuid(), null, null, "Support book", "Reader", "reader@example.test",
                "42", status, 3, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Guid.NewGuid(), "Unconfirmed", null,
                true, true, null, false, false, "cwa", "epub", false, DateTimeOffset.UtcNow, "reader@kindle.com", true);
            // A send CWA accepted whose arrival is unconfirmed is finished work, so it is in the history; an unknown outcome is current.
            var finished = status == "Submitted";
            if (isHistory)
            {
                IReadOnlyList<PublishingHistoryItemResponse> items = finished
                    ? [new PublishingHistoryItemResponse("Kindle", null, null, attempt, [attempt])]
                    : [];
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PublishingHistoryResponse(items, items.Count, 1, 25))
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PublishingQueueResponse([], [], finished ? [] : [attempt]))
            });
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
