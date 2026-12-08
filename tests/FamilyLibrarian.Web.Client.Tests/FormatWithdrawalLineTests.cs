using System.Net;
using System.Net.Http.Json;
using Bunit;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// 77-06: the one fact an administrator cannot otherwise see once a request is closed (a copy nobody needs any more that
/// its source has not confirmed cancelling) and the one action there is. The server decides; this only draws it.
/// </summary>
[TestClass]
public sealed class FormatWithdrawalLineTests
{
    private static readonly Guid RequestId = Guid.NewGuid();

    private static BookRequestFormatResponse Format(string mediaType, bool canRetry) =>
        new(Guid.NewGuid(), mediaType, "Cancelled", "WithdrawalPending", "Withdrawal pending", null,
            new FormatAttentionResponse(
                "WithdrawalPending", "None", null,
                "Nothing needs this copy any more. Waiting for example-source to confirm the cancellation.",
                "Withdrawal pending", 0, 0, [], [], canRetry));

    [TestMethod]
    public async Task APendingWithdrawalShowsWhatIsWaitingAndOffersARetryThatPostsToTheFormatsRoute()
    {
        var format = Format("Audiobook", canRetry: true);
        await using var context = NewContext(HttpStatusCode.NoContent, out var server);
        var cut = context.Render<FormatWithdrawalLine>(parameters => parameters
            .Add(line => line.RequestId, RequestId)
            .Add(line => line.Format, format));

        StringAssert.Contains(cut.Markup, "Nothing needs this copy any more.");
        StringAssert.Contains(cut.Markup, "data-media-type=\"Audiobook\"");
        Assert.AreEqual("settings/sources", cut.Find("a").GetAttribute("href"));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Retry withdrawal now").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        Assert.AreEqual(
            $"/api/v1/admin/requests/{RequestId}/formats/{format.FormatId}/withdrawal/retry", server.Posts[0]);
    }

    [TestMethod]
    public async Task ARefusedRetryShowsTheHostsExplanationAndNothingElseChanges()
    {
        await using var context = NewContext(HttpStatusCode.Conflict, out var server);
        var cut = context.Render<FormatWithdrawalLine>(parameters => parameters
            .Add(line => line.RequestId, RequestId)
            .Add(line => line.Format, Format("Ebook", canRetry: true)));

        cut.FindAll("button").Single().Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(cut.Markup, "Nothing needs this copy any more.", "The line is still there.");
    }

    [TestMethod]
    public async Task NothingIsDrawnWhenThereIsNoWithdrawalToRetry()
    {
        await using var context = NewContext(HttpStatusCode.NoContent, out _);
        var none = context.Render<FormatWithdrawalLine>(parameters => parameters
            .Add(line => line.RequestId, RequestId)
            .Add(line => line.Format, Format("Ebook", canRetry: false)));
        var noAttention = context.Render<FormatWithdrawalLine>(parameters => parameters
            .Add(line => line.RequestId, RequestId)
            .Add(line => line.Format, new BookRequestFormatResponse(
                Guid.NewGuid(), "Ebook", "Requested", "AcquisitionInProgress", "Fetching", null, null)));

        Assert.IsFalse(none.Markup.Contains("Retry withdrawal now", StringComparison.Ordinal));
        Assert.IsFalse(noAttention.Markup.Contains("format-withdrawal-line", StringComparison.Ordinal));
    }

    private static BunitContext NewContext(HttpStatusCode status, out FakeServer server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var fake = new FakeServer(status);
        var http = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new AdminRequestsApiClient(http, new AntiforgeryTokenProvider(http)));
        server = fake;
        return context;
    }

    private sealed class FakeServer(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string> Posts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/antiforgery/token", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "test-token" }) });
            }

            Posts.Add(request.RequestUri.AbsolutePath);
            return Task.FromResult(status == HttpStatusCode.Conflict
                ? new HttpResponseMessage(status) { Content = JsonContent.Create(new { message = "Nothing is waiting." }) }
                : new HttpResponseMessage(status));
        }
    }
}
