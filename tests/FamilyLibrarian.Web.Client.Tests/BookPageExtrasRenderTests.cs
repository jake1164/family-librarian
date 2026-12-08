using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Client.Catalog;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class BookPageExtrasRenderTests
{
    [TestMethod]
    public async Task AnOrdinaryRequestAsksForNeitherACommentNorAVersion()
    {
        var html = await RenderAsync<RequestExtras>([]);

        StringAssert.Contains(html, "Add a comment");
        StringAssert.Contains(html, "Advanced options");
        Assert.IsFalse(html.Contains("Anything we should know?", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("Which version do you need?", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AVersionRequestNeverHidesItsFields()
    {
        var html = await RenderAsync<RequestExtras>(new()
        {
            [nameof(RequestExtras.VersionKind)] = "Edition",
            [nameof(RequestExtras.VersionDetails)] = "the illustrated one"
        });

        StringAssert.Contains(html, "Which version do you need?");
        StringAssert.Contains(html, "Describe the version needed");
        Assert.IsFalse(html.Contains("Advanced options", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AskingForADifferentCopyOpensTheVersionChoice()
    {
        var html = await RenderAsync<RequestExtras>(new() { [nameof(RequestExtras.RequireSpecificVersion)] = true });

        StringAssert.Contains(html, "Which version do you need?");
    }

    [TestMethod]
    public async Task EditionsAreOnlyCountedUntilAskedFor()
    {
        var html = await RenderAsync<EditionsButton>(new()
        {
            [nameof(EditionsButton.Editions)] = new CatalogEditionResponse[]
            {
                new("A Quiet Harbour", "9781111111111", "Hardcover", null),
                new("A Quiet Harbour", "9782222222222", "Ebook", null)
            }
        });

        StringAssert.Contains(html, "2 known editions");
        Assert.IsFalse(html.Contains("9781111111111", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AnExistingRequestLinksToItselfAndOffersOnlyTheOtherFormat()
    {
        var request = new BookRequestResponse(
            Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.NewGuid(), "A Quiet Harbour", [], null,
            "PendingAcquisition", "Waiting", true, [new BookRequestFormatResponse(Guid.NewGuid(), "Ebook", "Pending")],
            null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [], 1);

        var html = await RenderAsync<ExistingRequestPanel>(new()
        {
            [nameof(ExistingRequestPanel.Requests)] = new[] { request },
            [nameof(ExistingRequestPanel.OtherFormat)] = "Audiobook"
        });

        StringAssert.Contains(html, "requests?request=11111111-1111-1111-1111-111111111111");
        StringAssert.Contains(html, "Also request the audiobook");
        Assert.IsFalse(html.Contains("Request this book", StringComparison.Ordinal));
    }

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().AddMudServices()
            .AddSingleton<IJSRuntime, NoJs>()
            .AddSingleton<NavigationManager, NoNavigation>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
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
