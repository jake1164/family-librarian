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
/// A source card asks the administrator for nothing about the source's job history: there is no restore or history
/// control, whether the source is unchanged or a different instance now answers.
/// </summary>
[TestClass]
public sealed class ExternalProviderSourceCardTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ASourceCardHasNoRestoreOrHistoryControl(bool instanceReplaced)
    {
        await using var context = NewContext(instanceReplaced);
        var cut = context.Render<ExternalProviders>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Instance: instance-a"));

        Assert.IsFalse(cut.Markup.Contains("restored", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cut.Markup.Contains("History", StringComparison.Ordinal));
        Assert.AreEqual(instanceReplaced, cut.Markup.Contains("different instance id", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ArchivedSourcesAreListedAsHistoryOnlyWhenThereAreAny(bool any)
    {
        await using var context = NewContext(instanceReplaced: false, archived: any);
        var cut = context.Render<ExternalProviders>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Instance: instance-a"));

        cut.WaitForAssertion(() => Assert.AreEqual(any, cut.Markup.Contains("Archived sources", StringComparison.Ordinal)));
        Assert.AreEqual(any, cut.Markup.Contains("Retired Source (retired-source), removed", StringComparison.Ordinal));
    }

    private static BunitContext NewContext(bool instanceReplaced, bool archived = false)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("admin");
        var http = new HttpClient(new FakeServer(instanceReplaced, archived)) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new ExternalProviderApiClient(http, antiforgery));
        context.Services.AddSingleton(new MetadataIntegrationsApiClient(http, antiforgery));
        context.Services.AddSingleton(new AdminRequestsApiClient(http, antiforgery));
        context.Services.AddSingleton(new GutenbergCatalogApiClient(http, antiforgery));
        context.Services.AddSingleton(provider => new LiveUpdatesService(new NoConnection(),
            provider.GetRequiredService<AuthenticationStateProvider>(), NullLogger<LiveUpdatesService>.Instance));
        return context;
    }

    private sealed class FakeServer(bool instanceReplaced, bool archived) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            // Everything else on the page is informational and optional.
            Task.FromResult(request.RequestUri!.AbsolutePath.Trim('/') switch
            {
                "api/v1/admin/external-providers" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { Provider() })
                },
                "api/v1/admin/external-providers/archived" when archived => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[]
                    {
                        new ArchivedExternalProviderResponse("retired-source", "Retired Source", DateTimeOffset.UtcNow)
                    })
                },
                _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            });

        private ExternalProviderResponse Provider() => new(
            Guid.NewGuid(), "example-source", "Example Source", "http://example-source.test", true, "Daily", 3, false, null, null,
            "2", "1.0.0", "features:acquire-withdrawal", "instance-a", instanceReplaced, "Healthy", "Available", "Available",
            null, null, DateTimeOffset.UtcNow, true, "ok", [], "Medium", null, null, true);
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
