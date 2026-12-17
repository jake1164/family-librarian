using System.Net;
using System.Net.Http.Json;
using AngleSharp.Dom;
using Bunit;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Web.Client.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// The one card that follows a chosen copy: what the administrator's clicks send (and what closing never sends), what a
/// card shows at each stage, and how the other copies step back for it.
/// </summary>
[TestClass]
public sealed class ProviderCopyCardTests
{
    private static readonly Guid RequestId = Guid.NewGuid();
    private static readonly Guid FormatId = Guid.NewGuid();
    private static readonly Guid JobId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReviewingACopyExplainsTheWaitingJobAndClosingItSendsNothing(bool inspectionAllowed)
    {
        var server = new Server { DirectConflict = new { message = "The selected result has changed.", searchAgain = true } };
        await using var context = NewContext(server);
        var closed = 0;
        const string inspectionPath = "/admin/provider-candidate/record-1";
        var draft = Draft();
        var candidate = draft.Candidate with
        {
            InspectionUri = inspectionAllowed ? inspectionPath : null,
            InspectionRestricted = true,
            CostState = "None",
            CostSummary = "Reported free for this account.",
            CostObservedAtUtc = Now
        };

        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters
            .Add(panel => panel.RequestId, RequestId)
            .Add(panel => panel.Draft, draft with { Candidate = candidate })
            .Add(panel => panel.DraftClosed, () => closed++));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "The selected result has changed."));
        StringAssert.Contains(cut.Markup, "Requesting a copy from Example Source");
        StringAssert.Contains(cut.Markup, "only if it does not count against the account");
        StringAssert.Contains(cut.Markup, "Reported free for this account.");
        StringAssert.Contains(cut.Markup, "Cost read ");
        if (inspectionAllowed)
        {
            var link = cut.Find("a.source-inspection-link");
            Assert.AreEqual(inspectionPath, link.GetAttribute("href"));
            Assert.AreEqual("Open provider record", link.TextContent);
        }
        else
        {
            Assert.IsEmpty(cut.FindAll("a.source-inspection-link"));
            StringAssert.Contains(cut.Markup, "External provider access is restricted to trusted networks");
        }
        StringAssert.Contains(cut.Markup, "Allowed with conditions");

        Button(cut, "Close").Click();

        Assert.AreEqual(1, closed);
        Assert.HasCount(1, server.Posts, "Only the request; nothing was approved.");
    }

    [TestMethod]
    public async Task OnePressRequestsTheCopyAndApprovesTheChoiceThatCannotCount()
    {
        var server = new Server { Response = Waiting("offer-1") };
        await using var context = NewContext(server);
        var closed = 0;
        context.Render<ProviderApprovalPanel>(parameters => parameters
            .Add(panel => panel.RequestId, RequestId)
            .Add(panel => panel.Draft, Draft())
            .Add(panel => panel.DraftClosed, () => closed++))
            .WaitForAssertion(() => Assert.HasCount(2, server.Posts));

        Assert.AreEqual(1, closed);
        StringAssert.Contains(server.Posts[0], $"/formats/{FormatId}/direct-acquisitions/example-source/copy-1");
        StringAssert.Contains(server.Posts[0], "supervisedSearch=True");
        StringAssert.Contains(server.Posts[0], "acknowledgeCompetingDownload=False");
        StringAssert.Contains(server.Posts[1], $"/provider-interactions/{JobId}/approve");
        StringAssert.Contains(server.Bodies[1], "offer-1");
        StringAssert.Contains(server.Bodies[1], "when-free");
    }

    [TestMethod]
    [DataRow(true, null, null, null)]
    [DataRow(false, "I accept.", null, null)]
    [DataRow(false, null, "Check the account first.", null)]
    [DataRow(false, null, null, "I have checked that my account can take this download now.")]
    public async Task OnePressNeverApprovesAChoiceThatCountsOrAsksForMore(
        bool allowsCost, string? statement, string? warning, string? confirmation)
    {
        var waiting = Waiting("offer-1");
        var server = new Server
        {
            Response = waiting with
            {
                Approvals =
                [
                    waiting.Approvals[0] with
                    {
                        Confirmation = confirmation,
                        Actions =
                        [
                            new ProviderApprovalActionResponse(
                                "choice", "Download it", allowsCost, null, null, warning is null ? [] : [warning], statement)
                        ]
                    }
                ]
            }
        };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters
            .Add(panel => panel.RequestId, RequestId)
            .Add(panel => panel.Draft, Draft()));

        cut.WaitForAssertion(() => Button(cut, "Download it"));
        Assert.HasCount(1, server.Posts, "Only the request; the choice waits on the card.");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ARefusedDraftShowsTheCorrectRecoveryAction(bool staleResult)
    {
        var server = new Server
        {
            DirectConflict = new
            {
                message = staleResult ? "The selected result has changed." : "An earlier acquisition is still open.",
                searchAgain = staleResult,
                blockingJobId = staleResult ? (Guid?)null : JobId
            },
            Response = Cards(Copy("NeedsDecision", "Needs identification") with { CanReconcile = true })
        };
        await using var context = NewContext(server);
        var closed = false;
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters
            .Add(panel => panel.RequestId, RequestId)
            .Add(panel => panel.Draft, Draft())
            .Add(panel => panel.DraftClosed, () => closed = true));

        cut.WaitForAssertion(() =>
        {
            Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Contains("Try again", StringComparison.Ordinal)));
            StringAssert.Contains(cut.Markup, staleResult ? "The selected result has changed." : "An earlier acquisition is still open.");
        });

        if (staleResult)
        {
            var link = cut.FindAll("a").Single(anchor => anchor.TextContent.Trim() == "Go to search results");
            Assert.AreEqual($"admin/requests/{RequestId}#supervised-{FormatId:N}", link.GetAttribute("href"));
        }
        else
        {
            Button(cut, "Open blocking acquisition").Click();
            cut.WaitForAssertion(() => Assert.IsTrue(closed));
            Button(cut, "Finish checking saved copy").Click();
            cut.WaitForAssertion(() => StringAssert.Contains(server.Posts.Last(), $"/approvals/{JobId}/reconcile"));
        }

        Assert.HasCount(1, server.Posts.Where(path => path.Contains("/direct-acquisitions/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ClosingTheChoicesApprovesNothingAndForgetsWhatWasTicked()
    {
        var server = new Server { Response = Waiting("offer-1") };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));
        cut.WaitForAssertion(() => cut.Find("input[type=checkbox]"));
        cut.Find("input[type=checkbox]").Change(true);
        Assert.IsFalse(Button(cut, "Approve when eligible").HasAttribute("disabled"));

        Button(cut, "Close without approving").Click();

        Assert.IsEmpty(cut.FindAll("input[type=checkbox]"));
        Assert.HasCount(1, cut.FindAll("[data-copy-card]"), "The same job's card stays.");
        Button(cut, "Review and approve").Click();
        Assert.IsTrue(Button(cut, "Approve when eligible").HasAttribute("disabled"), "Reopening starts unticked.");
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task WhatWasTickedForOneOfferIsNotCarriedToAChangedOne()
    {
        var server = new Server { Response = Waiting("offer-1") };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));
        cut.WaitForAssertion(() => cut.Find("input[type=checkbox]"));
        cut.Find("input[type=checkbox]").Change(true);

        server.Response = Waiting("offer-2");
        cut.Render(parameters => parameters.Add(panel => panel.Revision, 1));

        cut.WaitForAssertion(() => Assert.IsTrue(Button(cut, "Approve when eligible").HasAttribute("disabled")));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task ApprovingSendsExactlyTheChoiceShownForTheOfferShown()
    {
        var server = new Server { Response = Waiting("offer-1") };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));
        cut.WaitForAssertion(() => cut.Find("input[type=checkbox]"));

        cut.Find("input[type=checkbox]").Change(true);
        Button(cut, "Approve when eligible").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(server.Posts[0], $"/provider-interactions/{JobId}/approve");
        StringAssert.Contains(server.Bodies[0], "offer-1");
        StringAssert.Contains(server.Bodies[0], "when-free");
    }

    [TestMethod]
    public async Task OnceApprovalIsRecordedTheSourcesRemainingChoicesStayFoldedUntilAskedFor()
    {
        var waiting = Waiting("offer-2");
        var server = new Server { Response = waiting with { Copies = [Copy("ApprovedWaiting", "Approved, waiting", canCancel: true)] } };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));
        cut.WaitForAssertion(() => Button(cut, "Change approval"));
        Assert.IsEmpty(cut.FindAll("input[type=checkbox]"));

        Button(cut, "Change approval").Click();
        Assert.IsTrue(Button(cut, "Approve when eligible").HasAttribute("disabled"));
        Button(cut, "Close without changing").Click();

        Assert.IsEmpty(cut.FindAll("input[type=checkbox]"));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task TheSameCardCarriesTheCopyFromApprovalToDelivery()
    {
        var server = new Server { Response = Cards(Copy("ApprovedWaiting", "Approved, waiting", canCancel: true)) };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));
        cut.WaitForAssertion(() => cut.Find($"[data-copy-card='{JobId}'][data-copy-stage='ApprovedWaiting']"));
        Button(cut, "Withdraw approval");
        Assert.IsFalse(cut.Markup.Contains("Last checked", StringComparison.Ordinal), "No time was reported.");
        Assert.IsFalse(cut.Markup.Contains("checks again", StringComparison.Ordinal), "No time was reported.");

        server.Response = Cards(Copy("Downloading", "Downloading") with { ProgressPercent = 40 });
        cut.Render(parameters => parameters.Add(panel => panel.Revision, 1));
        cut.WaitForAssertion(() => cut.Find($"[data-copy-card='{JobId}'][data-copy-stage='Downloading']"));
        StringAssert.Contains(cut.Markup, "40% done");

        server.Response = Cards(Copy("Delivered", "Available") with
        {
            ChipStatus = "Available", DeliveryUrl = "https://library.example.test/item/1"
        });
        cut.Render(parameters => parameters.Add(panel => panel.Revision, 2));
        cut.WaitForAssertion(() => cut.Find($"[data-copy-card='{JobId}'][data-copy-stage='Delivered']"));
        var link = cut.FindAll("a").Single(anchor => anchor.TextContent.Contains("Open in the family library", StringComparison.Ordinal));
        Assert.AreEqual("https://library.example.test/item/1", link.GetAttribute("href"));
        Assert.AreEqual("noopener noreferrer", link.GetAttribute("rel"));
        Assert.IsFalse(cut.Markup.Contains("Cancel this copy", StringComparison.Ordinal));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task AWithdrawalIsShownOnTheCardWithItsRetryAndNoApprovalOrCancel()
    {
        var server = new Server
        {
            Response = Cards(Copy("Withdrawing", "Withdrawal pending") with
            {
                CanRetryWithdrawal = true, LastCheckedAtUtc = Now, Alternatives = ProviderCopyRules.Closed
            })
        };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Withdrawal pending"));
        StringAssert.Contains(cut.Markup, "Last checked");
        Assert.IsEmpty(cut.FindAll("input[type=checkbox]"));
        Assert.IsFalse(cut.Markup.Contains("Cancel this copy", StringComparison.Ordinal));

        Button(cut, "Retry withdrawal now").Click();

        cut.WaitForAssertion(() => StringAssert.Contains(server.Posts.Single(), $"/formats/{FormatId}/withdrawal/retry"));
    }

    [TestMethod]
    public async Task WhatTheSourceNeverSaidIsUnknownRatherThanGuessed()
    {
        var server = new Server
        {
            Response = Cards(Copy("AwaitingApproval", "Needs approval") with
            {
                Release = new ProviderCopyReleaseResponse(
                    "The Salt Orchard", null, null, null, null, null, null, null, "Unknown", null, null, null, null, Now)
            })
        };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));

        cut.WaitForAssertion(() => Assert.HasCount(5, cut.FindAll("dd").Where(item => item.TextContent.Trim() == "Unknown").ToArray()));
    }

    [TestMethod]
    public async Task EachCopyThatCouldCountCarriesItsRatioAndAWarningBelowOne()
    {
        var server = new Server
        {
            Account = new ProviderAccountResponse(
                "acct-1", "Example account", [], 0, true, new ProviderAccountObservationResponse("Current"),
                new ProviderAccountFactsResponse(UploadedBytes: 3000, DownloadedBytes: 1000), null)
        };
        await using var context = NewContext(server);
        var cut = context.Render<SupervisedCopiesPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));

        // Two permitted copies of 4096 bytes each; the blocked one has no line.
        cut.WaitForAssertion(() => Assert.HasCount(2, cut.FindAll("[data-ratio]")));
        StringAssert.Contains(cut.Find("[data-ratio]").TextContent, "Ratio 3.00 → 0.58 if counted.");
        Assert.HasCount(2, cut.FindAll("[data-ratio-warning]"));
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task ACopyThatNeedsApprovalIsOpenedForReviewWithoutAskingTheSource()
    {
        var server = new Server();
        await using var context = NewContext(server);
        ProviderCopyDraft? draft = null;
        var cut = context.Render<SupervisedCopiesPanel>(parameters => parameters
            .Add(panel => panel.RequestId, RequestId)
            .Add(panel => panel.ReviewRequested, value => draft = value));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Second copy"));

        cut.FindAll("button").First(button => button.TextContent.Trim() is "Download" or "Download when available").Click();

        Assert.AreEqual("copy-1", draft?.Candidate.ProviderResultId);
        Assert.AreEqual(FormatId, draft?.RequestFormatId);
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    [DataRow(ProviderCopyRules.Closed, true)]
    [DataRow(ProviderCopyRules.AcknowledgeToStart, false)]
    public async Task TheOtherCopiesCollapseWhileOneIsChosenAndBlockedOnesStayInspectable(string alternatives, bool disabled)
    {
        var server = new Server();
        await using var context = NewContext(server);
        Guid? opened = null;
        var chosen = Copy("ApprovedWaiting", "Approved, waiting") with { Alternatives = alternatives, CandidateReference = "copy-1" };
        var cut = context.Render<SupervisedCopiesPanel>(parameters => parameters
            .Add(panel => panel.RequestId, RequestId)
            .Add(panel => panel.Copies, [chosen])
            .Add(panel => panel.OpenCopyRequested, value => opened = value));

        cut.WaitForAssertion(() => cut.Find("[data-alternatives]"));
        var others = cut.Find("[data-alternatives]");
        Assert.IsFalse(others.HasAttribute("open"), "The other copies start collapsed.");
        StringAssert.Contains(others.TextContent, "Second copy");
        Assert.IsFalse(others.TextContent.Contains("First copy", StringComparison.Ordinal), "The chosen copy is not an alternative.");
        var action = others.QuerySelectorAll("button").Single();
        Assert.AreEqual(disabled, action.HasAttribute("disabled"));
        var tooltip = cut.FindComponents<MudBlazor.MudTooltip>()
            .Single(item => item.Markup.Contains("Download", StringComparison.Ordinal)).Instance;
        Assert.AreEqual(!disabled, tooltip.Disabled);
        Assert.AreEqual(disabled, tooltip.Text?.Contains("(Approved, waiting)", StringComparison.Ordinal) == true);
        var blocked = cut.Find("[data-blocked-candidates]");
        StringAssert.Contains(blocked.TextContent, "Excluded by this source.");
        Assert.IsEmpty(blocked.QuerySelectorAll("button"));
        Button(cut, "Show its card").Click();
        Assert.AreEqual(JobId, opened);
        Assert.IsEmpty(server.Posts);
    }

    [TestMethod]
    public async Task ACheckAndACostReadingAreShownAsTheSeparateFactsTheyAre()
    {
        var server = new Server
        {
            Response = Cards(Copy("ApprovedHeld", "Approved, held") with
            {
                HoldMessage = "The source asked for a wait.", HoldSinceUtc = Now, LastCheckedAtUtc = Now.AddMinutes(10),
                ObservedCost = "Counted in full.", ObservedCostAtUtc = Now
            })
        };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "The source asked for a wait."));
        StringAssert.Contains(cut.Markup, "Held since");
        StringAssert.Contains(cut.Markup, "Last checked");
        StringAssert.Contains(cut.Markup, "Cost last read");
        Assert.IsFalse(cut.Markup.Contains("checks again", StringComparison.Ordinal), "No next check was reported.");

        server.Response = Cards(Copy("ApprovedHeld", "Approved, held") with { ObservedCost = "Counted in full." });
        cut.Render(parameters => parameters.Add(panel => panel.Revision, 1));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "read time not given"));
        Assert.IsFalse(cut.Markup.Contains("Cost last read", StringComparison.Ordinal));
        Assert.IsFalse(cut.Markup.Contains("Last checked", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TheExactCeilingIsShownBeforeACountedChoiceAndAWithheldOneSaysWhy()
    {
        var server = new Server
        {
            Response = Persistent(
                "None",
                [
                    new ProviderApprovalActionResponse(
                        "allow-cost", "Download and count it", true, "Unknown", null, [], "I accept.", 5_000_000)
                ])
        };
        server.Response = server.Response with
        {
            Approvals = [server.Response.Approvals[0] with { WithheldReason = "A choice is not offered." }]
        };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "A choice is not offered."));
        StringAssert.Contains(cut.Markup, "Counted-cost ceiling");
        StringAssert.Contains(cut.Markup, $"({5_000_000:N0} bytes)");
        Assert.IsTrue(Button(cut, "Download and count it").HasAttribute("disabled"));
    }

    [TestMethod]
    public async Task TheAccountConfirmationSitsBesideTheApprovalAndNeedsItsOwnTick()
    {
        var server = new Server
        {
            Response = Persistent(
                "Active",
                [
                    new ProviderApprovalActionResponse(
                        "ack-account-headroom", "Confirm account capacity", false, null, null, [],
                        "This account can take one more download.", ConfirmsHold: true)
                ])
        };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, RequestId));

        cut.WaitForAssertion(() => cut.Find("[data-hold-confirmation]"));
        StringAssert.Contains(cut.Find("[data-approval-terms]").TextContent, $"({5_000_000:N0} bytes)");
        Assert.IsEmpty(cut.FindAll("button").Where(button => button.TextContent.Trim() == "Change approval"));
        Assert.IsTrue(Button(cut, "Confirm account capacity").HasAttribute("disabled"));

        cut.FindAll("[data-hold-confirmation] input[type=checkbox]")[0].Change(true);
        Assert.IsTrue(Button(cut, "Confirm account capacity").HasAttribute("disabled"), "The statement itself is not ticked.");
        cut.FindAll("[data-hold-confirmation] input[type=checkbox]")[1].Change(true);
        Button(cut, "Confirm account capacity").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, server.Posts));
        StringAssert.Contains(server.Bodies[0], "ack-account-headroom");
        StringAssert.Contains(server.Bodies[0], "offer-2");
    }

    /// <summary>An approval-card response for a job on persistent terms, in the given authorization state.</summary>
    private static ProviderApprovalsResponse Persistent(string state, ProviderApprovalActionResponse[] actions)
    {
        var granted = state == "Active";
        return new(
            [
                new ProviderApprovalResponse(
                    JobId, FormatId, "Example Source", "held", "Waiting.", "offer-2", "I confirm.", actions, null, null,
                    new ProviderApprovalAuthorizationResponse(
                        state, granted ? "allow-cost" : null, granted ? true : null, granted ? Now : null, null,
                        "Persistent", granted ? 5_000_000 : null),
                    true, null, false)
            ], [], [Copy(granted ? "ApprovedHeldAction" : "AwaitingApproval", "Needs you", canCancel: true)]);
    }

    private static IElement Button<T>(IRenderedComponent<T> cut, string text) where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.FindAll("button").Single(button => button.TextContent.Trim() == text);

    private static BunitContext NewContext(Server server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var http = new HttpClient(server) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new AdminRequestsApiClient(http, antiforgery));
        context.Services.AddSingleton(new MediaAssetsApiClient(http, antiforgery));
        context.Services.AddSingleton(new ProviderApprovalApiClient(http, antiforgery));
        context.Services.AddSingleton(new ProviderInteractionsApiClient(http, antiforgery));
        context.Services.AddSingleton(new SupervisedSearchApiClient(http, antiforgery));
        context.Services.AddSingleton(new FamilyLibrarian.Web.Client.Providers.ExternalProviderApiClient(http, antiforgery));
        context.Render<MudBlazor.MudPopoverProvider>();
        return context;
    }

    private static ProviderCopyDraft Draft() =>
        new(FormatId, "Ebook", "example-source", "Example Source", Now, Candidate("copy-1", "First copy", "Conditional", null));

    private static SupervisedCandidateResponse Candidate(string id, string title, string availability, string? reason) =>
        new(id, title, "Corvin Hale", $"{id}.epub", "epub", "en", 4096, "StrictTitleAuthor", null, null, null, true,
            availability, reason, "Incurred", "Counts against an allowance.", null);

    private static ProviderApprovalsResponse Waiting(string offerId) => new(
        [
            new ProviderApprovalResponse(
                JobId, FormatId, "Example Source", "awaiting-approval", "Choose.", offerId, null,
                [new ProviderApprovalActionResponse("when-free", "Approve when eligible", false, null, null, [], null)],
                null, null, null, true, null, false)
        ], [], [Copy("AwaitingApproval", "Needs approval", canCancel: true)]);

    private static ProviderApprovalsResponse Cards(params ProviderCopyResponse[] copies) => new([], [], copies);

    private static ProviderCopyResponse Copy(string stage, string label, bool canCancel = false) => new(
        JobId, FormatId, "Ebook", "example-source", "Example Source", "copy-1", null, stage, "Requested", null, label,
        $"{label}.", ProviderCopyRules.AcknowledgeToStart, canCancel, false, null, null, null, null, null, null, null, null, null);

    private sealed class Server : HttpMessageHandler
    {
        public ProviderApprovalsResponse Response { get; set; } = new([], []);
        public object? DirectConflict { get; init; }

        public ProviderAccountResponse? Account { get; init; }

        public List<string> Posts { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                Posts.Add(request.RequestUri.PathAndQuery);
                Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
                return path.Contains("/direct-acquisitions/", StringComparison.Ordinal)
                    ? DirectConflict is null
                        ? Json(new ManualAcquisitionInProgressResponse(JobId), HttpStatusCode.Accepted)
                        : Json(DirectConflict, HttpStatusCode.Conflict)
                    : path.EndsWith("/approve", StringComparison.Ordinal)
                        ? Json(new ProviderApprovalCommandResponse("Approved", null, null, null, null))
                        : path.EndsWith("/reconcile", StringComparison.Ordinal)
                            ? new HttpResponseMessage(HttpStatusCode.Accepted)
                        : new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (Account is not null && path.EndsWith("/external-providers/", StringComparison.Ordinal))
            {
                return Json(new[] { new { Id = Guid.Empty, ProviderId = "example-source" } });
            }

            if (Account is not null && path.EndsWith("/accounts", StringComparison.Ordinal))
            {
                return Json(new ProviderAccountsResponse("Available", [Account]));
            }

            if (path.EndsWith("/approvals", StringComparison.Ordinal))
            {
                return Json(Response);
            }

            if (path.EndsWith("/supervised-searches", StringComparison.Ordinal))
            {
                return Json(new SupervisedSearchResponse(true,
                [
                    new SupervisedFormatResponse(FormatId, "Ebook", true,
                    [
                        new SupervisedSourceResponse("example-source", "Example Source", Now, null, null, true,
                        [
                            Candidate("copy-1", "First copy", "Conditional", null),
                            Candidate("copy-2", "Second copy", "Conditional", null),
                            Candidate("copy-3", "Third copy", "Blocked", "Excluded by this source.")
                        ])
                    ])
                ]));
            }

            return path.EndsWith("/antiforgery/token", StringComparison.Ordinal)
                ? Json(new { token = "test" })
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(body) };
    }
}
