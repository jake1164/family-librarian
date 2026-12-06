using System.Net;
using System.Net.Http.Json;
using Bunit;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Realtime;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Gutenberg;
using FamilyLibrarian.Web.Client.Integrations;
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
/// The administrator's own control over whether a source's job history can be relied on (UI-first: it is not an environment
/// setting). A source marked possibly restored says so, and offers the one action that clears it.
/// </summary>
[TestClass]
public sealed class ExternalProviderHistoryContinuityTests
{
    [TestMethod]
    public async Task AWarningNamesTheDoubtAndConfirmingItSendsTheChangeAndRefreshes()
    {
        await using var context = NewContext(doubted: true, out var server);
        var cut = context.Render<ExternalProviders>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "may not be continuous"));
        StringAssert.Contains(cut.Markup, "An administrator restored this source from a backup.");

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "History reconciled").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Puts));
        Assert.AreEqual("api/v1/admin/external-providers/" + server.ProviderId + "/history-continuity", server.Puts[0].Path);
        Assert.AreEqual("""{"intact":true}""", server.Puts[0].Body);
        Assert.AreEqual("test-token", server.Token);
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("may not be continuous", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ASourceWithNoDoubtOffersToRecordARestoreAndShowsNoWarning()
    {
        await using var context = NewContext(doubted: false, out var server);
        var cut = context.Render<ExternalProviders>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "I restored this source from a backup"));
        Assert.IsFalse(cut.Markup.Contains("may not be continuous", StringComparison.Ordinal));

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "I restored this source from a backup").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Puts));
        Assert.AreEqual("""{"intact":false}""", server.Puts[0].Body);
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "may not be continuous"));
    }

    private static BunitContext NewContext(bool doubted, out FakeServer server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("admin");
        var fake = new FakeServer(doubted);
        var http = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new ExternalProviderApiClient(http, antiforgery));
        context.Services.AddSingleton(new MetadataIntegrationsApiClient(http, antiforgery));
        context.Services.AddSingleton(new AdminRequestsApiClient(http, antiforgery));
        context.Services.AddSingleton(new GutenbergCatalogApiClient(http, antiforgery));
        context.Services.AddSingleton(provider => new LiveUpdatesService(new NoConnection(),
            provider.GetRequiredService<AuthenticationStateProvider>(), NullLogger<LiveUpdatesService>.Instance));
        server = fake;
        return context;
    }

    private sealed class FakeServer(bool doubted) : HttpMessageHandler
    {
        private bool _doubted = doubted;

        public Guid ProviderId { get; } = Guid.NewGuid();

        public List<(string Path, string Body)> Puts { get; } = [];

        public string? Token { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (path.EndsWith("antiforgery/token", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "test-token" }) };
            }

            if (request.Method == HttpMethod.Put)
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                Puts.Add((path, body));
                Token = request.Headers.GetValues(AntiforgeryTokenProvider.HeaderName).Single();
                _doubted = body.Contains("false", StringComparison.Ordinal);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Provider()) };
            }

            if (path.TrimEnd('/') == "api/v1/admin/external-providers")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { Provider() }) };
            }

            // Everything else on the page is informational and optional.
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        private ExternalProviderResponse Provider() => new(
            ProviderId, "example-source", "Example Source", "http://example-source.test", true, "Daily", 3, false, null, null,
            "2", "1.0.0", "features:acquire-withdrawal", "instance-a", false, "Healthy", "Available", "Available", null, null,
            DateTimeOffset.UtcNow, true, "ok", [], "Medium", null, null, true,
            HistoryDoubtedAtUtc: _doubted ? DateTimeOffset.UtcNow : null,
            HistoryDoubtNote: _doubted ? "An administrator restored this source from a backup." : null);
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
