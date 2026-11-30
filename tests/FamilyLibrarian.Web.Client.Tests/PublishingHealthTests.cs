using Bunit;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Web.Client.Publishing;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class PublishingHealthTests
{
    [TestMethod]
    [DataRow(false, true, "Off")]
    [DataRow(true, false, "Needs setup")]
    [DataRow(true, true, "Service sign-in passed")]
    public async Task HealthLabelsSeparateOffMissingSetupAndVerifiedSignIn(bool enabled, bool configured, string label)
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var cut = context.Render<PublishingHealth>(parameters => parameters
            .Add(component => component.Enabled, enabled)
            .Add(component => component.Configured, configured)
            .Add(component => component.PassedLabel, "Service sign-in passed")
            .Add(component => component.Health, new PublishingCapabilityHealthResponse(DateTimeOffset.UtcNow, true, "Mail delivery still needs verification."))
            .Add(component => component.DraftChanged, true));
        Assert.AreEqual(label, cut.Find(".mud-chip-content").TextContent.Trim());
        StringAssert.Contains(cut.Markup, "Unsaved changes");
        StringAssert.Contains(cut.Markup, "Mail delivery still needs verification");
    }
}
