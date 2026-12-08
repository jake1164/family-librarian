using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Web.Client.Catalog;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class LibraryCopyPanelRenderTests
{
    private static readonly CandidateAvailabilityResponse OwnedEbook = new(
        [new FulfillmentOptionResponse(
            "cwa", "42", "Owned", "OwnedImport", "https://books.example.test/book/42",
            ReaderUri: "https://books.example.test/read/42/epub")],
        []);

    [TestMethod]
    public async Task SendingIsTheMainActionAndAskingAgainIsAQuietOne()
    {
        var html = await RenderAsync(canSendToKindle: true, showRequestActions: true);

        StringAssert.Contains(html, "Send to Kindle");
        StringAssert.Contains(html, "https://books.example.test/read/42/epub");
        StringAssert.Contains(html, "Wrong book, or need a different version?");
        StringAssert.Contains(html, "Request the audiobook");
        Assert.IsFalse(html.Contains("Request this book", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task NothingUnavailableIsOffered()
    {
        var html = await RenderAsync(canSendToKindle: false, showRequestActions: false);

        Assert.IsFalse(html.Contains("Send to Kindle", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("Wrong book", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("Request the", StringComparison.Ordinal));
    }

    private static async Task<string> RenderAsync(bool canSendToKindle, bool showRequestActions)
    {
        await using var services = new ServiceCollection().AddLogging().AddMudServices()
            .AddSingleton<IJSRuntime, NoJs>()
            .AddSingleton<NavigationManager, NoNavigation>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<LibraryCopyPanel>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    ["Copies"] = OwnedEbook,
                    ["CanSendToKindle"] = canSendToKindle,
                    ["ShowRequestActions"] = showRequestActions,
                    ["MissingFormat"] = "Audiobook"
                }))).ToHtmlString());
    }

    private sealed class NoNavigation : NavigationManager
    {
        public NoNavigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }
}
