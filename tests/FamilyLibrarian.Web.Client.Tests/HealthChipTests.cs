using Bunit;
using FamilyLibrarian.Web.Client.Settings;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>Every settings page shows health with the same words, and never claims a pass it did not get.</summary>
[TestClass]
public sealed class HealthChipTests
{
    [TestMethod]
    [DataRow(true, true, false, true, "Healthy")]
    [DataRow(true, true, false, false, "Issue")]
    [DataRow(true, true, false, null, "Not checked")]
    [DataRow(true, true, true, true, "Checking")]
    [DataRow(false, true, false, true, "Off")]
    [DataRow(true, false, false, true, "Needs setup")]
    [DataRow(false, false, true, null, "Needs setup")]
    public async Task TheChipNamesTheState(bool enabled, bool configured, bool checking, bool? succeeded, string expected)
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();

        var cut = context.Render<HealthChip>(parameters => parameters
            .Add(chip => chip.Enabled, enabled)
            .Add(chip => chip.Configured, configured)
            .Add(chip => chip.Checking, checking)
            .Add(chip => chip.Succeeded, succeeded));

        StringAssert.Contains(cut.Find("[data-health-chip]").TextContent, expected);
    }

    [TestMethod]
    public async Task ACheckThatCouldNotRunHidesTheOlderRecordedPass()
    {
        var state = new HealthCheckState();

        await state.RunAsync(() => throw new HttpRequestException("offline"), () => { });

        Assert.IsFalse(state.Checking);
        Assert.IsNull(state.Recorded(true));
        Assert.IsNull(state.Succeeded);
    }

    [TestMethod]
    public async Task ASlowEarlierCheckDoesNotOverwriteALaterOne()
    {
        var state = new HealthCheckState();
        var slow = new TaskCompletionSource<(bool, string?)?>();
        var first = state.RunAsync(() => slow.Task, () => { });

        await state.RunAsync(() => Task.FromResult<(bool, string?)?>((true, "new settings")), () => { });
        slow.SetResult((false, "old settings"));
        await first;

        Assert.AreEqual(true, state.Succeeded);
        Assert.AreEqual("new settings", state.Message);
    }
}
