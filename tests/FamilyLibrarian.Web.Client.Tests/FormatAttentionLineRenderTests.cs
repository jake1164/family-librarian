using System.Text.RegularExpressions;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// What an administrator sees for one format that needs them: the reason and the supported action, drawn from what the
/// server decided. The page draws no state of its own.
/// </summary>
[TestClass]
public sealed class FormatAttentionLineRenderTests
{
    private static readonly Guid RequestId = Guid.NewGuid();

    private static BookRequestFormatResponse Format(
        string mediaType, string state, string? reason, string code, string text = "A copy needs you.",
        int actionable = 0, int blocked = 0, string[]? blockedReasons = null, string label = "Needs approval") =>
        new(Guid.NewGuid(), mediaType, "Requested", code, label, null,
            new FormatAttentionResponse(code, state, reason, text, label, actionable, blocked, [], blockedReasons ?? []));

    [TestMethod]
    public async Task AnApprovalLinksStraightToTheRequestAndStatesTheCounts()
    {
        var html = await RenderAsync(Format("Ebook", "Administrator", "Approval", "AwaitingApproval",
            "2 copies found by Example Source waiting for your approval; 1 more blocked by source policy.",
            actionable: 2, blocked: 1, blockedReasons: ["Excluded by this source's policy."]));

        StringAssert.Contains(html, "data-attention-reason=\"Approval\"");
        StringAssert.Contains(html, "data-media-type=\"Ebook\"");
        StringAssert.Contains(html, "Review candidates");
        StringAssert.Contains(html, $"href=\"admin/requests/{RequestId}#supervised-copies\"");
        StringAssert.Contains(html, "2 copies found by Example Source");
        StringAssert.Contains(html, "1 blocked by policy: Excluded by this source&#x27;s policy.");
        StringAssert.Contains(html, "Needs approval");
    }

    [TestMethod]
    public async Task AFormatIsAlwaysDrawnOnItsOwnSoEbookAndAudiobookStaySeparate()
    {
        var ebook = await RenderAsync(Format("Ebook", "Administrator", "Approval", "AwaitingApproval"));
        var audiobook = await RenderAsync(Format("Audiobook", "None", null, "AcquisitionInProgress", label: "Fetching"));

        StringAssert.Contains(ebook, "data-media-type=\"Ebook\"");
        Assert.IsFalse(audiobook.Contains("format-attention-line", StringComparison.Ordinal),
            "Only the format that needs an administrator is drawn.");
    }

    [TestMethod]
    [DataRow("None")]
    [DataRow("Requester")]
    public async Task NothingIsDrawnWhenNoAdministratorIsNeeded(string state)
    {
        var html = await RenderAsync(Format("Ebook", state, null, "ApprovedWaiting", "Approval recorded."));

        Assert.IsFalse(Regex.IsMatch(html, "format-attention-line"), html);
        Assert.IsFalse(html.Contains("Review candidates", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task PublishingFailureGoesToThePublishingQueueToRetryTheExistingFile()
    {
        var html = await RenderAsync(Format("Audiobook", "Administrator", "PublishingFailure", "PublishingNeedsAttention",
            "Publishing failed. Retry publishing the file already received; nothing new is downloaded.",
            label: "Publishing failed"));

        StringAssert.Contains(html, "Retry publishing");
        StringAssert.Contains(html, "href=\"admin/publishing\"");
        StringAssert.Contains(html, "nothing new is downloaded");
    }

    [TestMethod]
    public async Task AProviderStepGoesToProviderInteractionsAndAnyOtherSourceActionToTheRequest()
    {
        var step = await RenderAsync(Format("Ebook", "Administrator", "ReadinessAction", "AwaitingProviderAction"));
        StringAssert.Contains(step, "Open provider interactions");
        StringAssert.Contains(step, "href=\"admin/provider-interactions\"");

        var paused = await RenderAsync(Format("Ebook", "Administrator", "ReadinessAction", "AcquisitionPaused"));
        StringAssert.Contains(paused, "Open request");
        StringAssert.Contains(paused, $"href=\"admin/requests/{RequestId}\"");

        var held = await RenderAsync(Format("Ebook", "Administrator", "ReadinessAction", "ApprovedHeldAction"));
        StringAssert.Contains(held, $"href=\"admin/requests/{RequestId}#provider-approval\"");
    }

    [TestMethod]
    public async Task MatchReviewOffersTheRequestReview()
    {
        var html = await RenderAsync(Format("Ebook", "Administrator", "MatchReview", "NoAcceptableCopy", label: "Needs review"));

        StringAssert.Contains(html, "Review request");
    }

    [TestMethod]
    public async Task OnTheRequestsOwnPageTheReasonIsShownWithoutAButtonToItself()
    {
        var html = await RenderAsync(
            Format("Ebook", "Administrator", "Approval", "AwaitingApproval"), showAction: false);

        StringAssert.Contains(html, "A copy needs you.");
        Assert.IsFalse(html.Contains("Review candidates", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SourceTextIsShownAsTextNeverAsMarkup()
    {
        var html = await RenderAsync(Format("Ebook", "Administrator", "Approval", "AwaitingApproval",
            "<img src=x onerror=alert(1)>", actionable: 1, blocked: 1, blockedReasons: ["<script>alert(1)</script>"]));

        Assert.IsFalse(html.Contains("<img", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(html.Contains("<script", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void TheServersWordsAreUsedAndTheClientInventsNoAwaitingNextCheck()
    {
        var format = new BookRequestFormatResponse(Guid.NewGuid(), "Ebook", "Requested", "AwaitingNextCheck", "Awaiting next check");
        Assert.AreEqual("Awaiting next check", AdminFormatPresentation.Description(format, null));

        var withoutProgress = new BookRequestFormatResponse(Guid.NewGuid(), "Ebook", "Requested");
        Assert.IsNull(AdminFormatPresentation.Description(withoutProgress, null),
            "A missing description stays missing; the page no longer guesses one.");

        var transfer = new AdminActiveAcquisitionResponse(
            RequestId, format.FormatId, "example-source", "Example Source", "Downloading", "A Book", 1024, 2048, null,
            DateTimeOffset.UtcNow);
        StringAssert.Contains(AdminFormatPresentation.Description(format, transfer)!, "Downloading via Example Source");
    }

    private static async Task<string> RenderAsync(BookRequestFormatResponse format, bool showAction = true)
    {
        await using var services = new ServiceCollection().AddLogging().AddMudServices()
            .AddSingleton<IJSRuntime, NoJs>().AddSingleton<NavigationManager, StubNavigation>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<FormatAttentionLine>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    ["RequestId"] = RequestId,
                    ["Format"] = format,
                    ["ShowAction"] = showAction
                }))).ToHtmlString());
    }

    private sealed class StubNavigation : NavigationManager
    {
        public StubNavigation() => Initialize("http://localhost/", "http://localhost/");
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
