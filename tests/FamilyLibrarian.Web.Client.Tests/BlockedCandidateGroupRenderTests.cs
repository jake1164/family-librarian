using System.Text.RegularExpressions;
using FamilyLibrarian.Web.Client.Pages.Admin;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>The shared collapsed disclosure for policy-blocked candidates (owner decision Q10).</summary>
[TestClass]
public sealed class BlockedCandidateGroupRenderTests
{
    [TestMethod]
    public async Task ItIsCollapsedByDefaultAndCanBeOpened()
    {
        var collapsed = await RenderAsync<BlockedCandidateGroup>(new() { ["Count"] = 2 });
        var expanded = await RenderAsync<BlockedCandidateGroup>(new() { ["Count"] = 2, ["Expanded"] = true });

        Assert.IsFalse(Regex.IsMatch(collapsed, @"<details[^>]*\sopen[\s=>]"));
        Assert.IsTrue(Regex.IsMatch(expanded, @"<details[^>]*\sopen[\s=>]"));
        StringAssert.Contains(collapsed, "<summary>2 copies blocked by the source&#x27;s policy</summary>");
    }

    [TestMethod]
    public async Task NothingIsRenderedWhenNothingIsBlocked()
    {
        var html = await RenderAsync<BlockedCandidateGroup>(new() { ["Count"] = 0 });

        Assert.IsTrue(string.IsNullOrWhiteSpace(html), html);
    }

    [TestMethod]
    [DataRow("Blocked", true)]
    [DataRow("blocked", true)]
    [DataRow("Unknown", false)]
    [DataRow("Conditional", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void OnlyAnExplicitBlockCounts(string? availability, bool expected) =>
        Assert.AreEqual(expected, BlockedCandidateGroup.IsBlocked(availability));

    [TestMethod]
    public async Task AReasonSaysWhenItWasReportedAndNeverPresentsItAsCurrentPolicy()
    {
        var observed = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<BlockedCandidateReason>(new()
        {
            ["Reason"] = "Excluded by policy.",
            ["ObservedAtUtc"] = (DateTimeOffset?)observed
        });
        var unrecorded = await RenderAsync<BlockedCandidateReason>(new() { ["Reason"] = "Excluded by policy." });

        StringAssert.Contains(html, "Blocked: Excluded by policy.");
        StringAssert.Contains(html, "Reported ");
        Assert.IsFalse(unrecorded.Contains("Reported", StringComparison.Ordinal), "No recorded time is not invented.");
        Assert.IsFalse(html.Contains("currently", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().AddMudServices()
            .AddSingleton<IJSRuntime, NoJs>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }
}
