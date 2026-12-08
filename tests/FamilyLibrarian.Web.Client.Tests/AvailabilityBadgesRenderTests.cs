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
public sealed class AvailabilityBadgesRenderTests
{
    [TestMethod]
    public async Task ACopyThatIsNotPublicDomainIsNeverAdvertisedAsFree()
    {
        var html = await RenderAsync(new AvailabilityFactResponse("DirectAcquisition", "Ebook"));

        StringAssert.Contains(html, "Copies found");
        Assert.IsFalse(html.Contains("Free", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task APublicDomainCopyIsAdvertisedAsFree()
    {
        var html = await RenderAsync(new AvailabilityFactResponse("DirectAcquisition", "Audiobook", IsPublicDomain: true));

        StringAssert.Contains(html, "Free to get");
    }

    private static async Task<string> RenderAsync(AvailabilityFactResponse fact)
    {
        await using var services = new ServiceCollection().AddLogging().AddMudServices()
            .AddSingleton<IJSRuntime, NoJs>()
            .AddSingleton<NavigationManager, NoNavigation>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<AvailabilityBadges>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    ["Availability"] = new CandidateAvailabilityRunResponse(true, [fact])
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
