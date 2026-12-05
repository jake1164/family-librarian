using Bunit;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Web.Client.Publishing;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>The named readiness results an administrator sees: kept apart, with Unverified never drawn as a pass.</summary>
[TestClass]
public sealed class PublishingReadinessChecksRenderTests
{
    [TestMethod]
    public async Task EachCheckIsShownByNameWithItsOwnResultAndAnUnverifiedPermissionIsNotAPass()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();

        var cut = context.Render<PublishingReadinessChecks>(parameters => parameters.Add(
            component => component.Checks,
            new[]
            {
                new PublishingReadinessCheckResponse("Connection and sign-in", "Passed", "Audiobookshelf answered."),
                new PublishingReadinessCheckResponse("Library access", "Passed", "The library was found."),
                new PublishingReadinessCheckResponse("Upload permission", "Unverified", "Audiobookshelf did not say."),
                new PublishingReadinessCheckResponse("Publishing", "NotChecked", "Nothing has been published yet.")
            }));

        var permission = cut.Find("[data-readiness-check='Upload permission']");
        StringAssert.Contains(permission.TextContent, "Unverified");
        Assert.IsFalse(permission.TextContent.Contains("Passed", StringComparison.Ordinal));
        StringAssert.Contains(permission.InnerHtml, "mud-chip-color-warning");
        StringAssert.Contains(cut.Find("[data-readiness-check='Publishing']").TextContent, "Not checked");
        StringAssert.Contains(cut.Find("[data-readiness-check='Connection and sign-in']").InnerHtml, "mud-chip-color-success");
        Assert.HasCount(4, cut.FindAll("li"));
    }

    [TestMethod]
    public async Task NothingIsRenderedBeforeAnyCheckExists()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();

        var cut = context.Render<PublishingReadinessChecks>();

        Assert.IsTrue(string.IsNullOrWhiteSpace(cut.Markup), cut.Markup);
    }
}
