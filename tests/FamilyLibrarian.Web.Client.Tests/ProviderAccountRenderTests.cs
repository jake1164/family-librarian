using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Bunit;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Web.Client.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Providers;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>What an administrator is shown of a source's accounts, beside an approval and on the Sources page.</summary>
[TestClass]
public sealed class ProviderAccountRenderTests
{
    private const string Confirmation = "I have checked that my account can take this download now.";
    private static readonly DateTimeOffset Observed = new(2026, 12, 4, 13, 2, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task TheApprovalCardShowsTheMatchedAccountAndLeavesTheTermsAsTheyWere()
    {
        var server = new Server { Copy = new("Matched", Account("Current", new(
            FreeDownloadAllowances: 9, OpenObligations: 2, ObligationLimit: 20, Warnings: []))) };
        await using var context = NewContext(server);

        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, Guid.NewGuid()));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Example source account"));
        var text = Text(cut.Find("[data-copy-account]"));
        StringAssert.Contains(text, "Approvals pending at the source: 1 of 5");
        StringAssert.Contains(text, "Free download allowances: 9");
        StringAssert.Contains(text, "Open obligations: 2 of 20. Observation time unknown.");
        StringAssert.Contains(text, "Ratio: Unknown");
        StringAssert.Contains(text, "Session: Unknown");
        StringAssert.Contains(text, "Warnings: none reported");
        StringAssert.Contains(text, At(Observed));
        StringAssert.Contains(text, "freshness policy not declared");
        // The source's own confirmation is still asked, unticked, and the choice still cannot be sent without it.
        StringAssert.Contains(cut.Markup, Confirmation);
        Assert.IsFalse(cut.Find("input[type=checkbox]").HasAttribute("checked"));
        Assert.IsTrue(cut.FindAll("button").Single(button => button.TextContent.Trim() == "Approve when eligible")
            .HasAttribute("disabled"));
    }

    [TestMethod]
    public async Task TheAccountIsReadAgainOnlyAfterTheCardsHaveBeen()
    {
        var server = new Server();
        await using var context = NewContext(server);
        var requestId = Guid.NewGuid();
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, requestId));
        cut.WaitForAssertion(() => Assert.AreEqual(1, server.AccountReads));

        var held = new TaskCompletionSource();
        server.HoldCards = held.Task;
        cut.Render(parameters => parameters.Add(panel => panel.Revision, 1));
        Assert.AreEqual(1, server.AccountReads, "The status the account follows has not been read yet.");

        held.SetResult();
        cut.WaitForAssertion(() => Assert.AreEqual(2, server.AccountReads));
    }

    [TestMethod]
    [DataRow("Unmatched", "cannot be matched to exactly one account")]
    [DataRow("Unavailable", "could not be read from the source")]
    public async Task WithoutACertainAccountTheCardShowsNoFacts(string state, string expected)
    {
        await using var context = NewContext(new Server { Copy = new(state) });

        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, Guid.NewGuid()));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, expected));
        Assert.IsEmpty(cut.FindAll("[data-provider-account]"));
    }

    [TestMethod]
    public async Task StaleFactsAreLabelledWithTheirOldReadTimeAndFailedRefresh()
    {
        var account = Account("Stale", new(BonusPoints: 9469), staleAfter: 3600) with
        {
            Observation = new("Stale", Observed, Observed.AddHours(2), null, "account-service-unreachable", 3600)
        };

        var text = await SourcesTextAsync(new("Available", [account]));

        StringAssert.Contains(text, $"last read {At(Observed)} (stale)");
        StringAssert.Contains(text, $"Last refresh failed {At(Observed.AddHours(2))} (account-service-unreachable)");
        StringAssert.Contains(text, "Bonus points: 9,469");
        StringAssert.Contains(text, "Warnings: Unknown");
    }

    [TestMethod]
    [DataRow("Unavailable", "Account information unavailable.")]
    [DataRow("NotConfigured", "Account facts: not set up at the source.")]
    public async Task WithoutAnObservationCapacityStillShowsAndNoFactDoes(string state, string expected)
    {
        var text = await SourcesTextAsync(new("Available", [Account(state, null)]));

        StringAssert.Contains(text, expected);
        StringAssert.Contains(text, "Approvals pending at the source: 1 of 5");
        Assert.IsFalse(text.Contains("Ratio", StringComparison.Ordinal), text);
    }

    [TestMethod]
    [DataRow(true, true, 30, "VIP: Active until ")]
    [DataRow(false, false, -30, "VIP: Ended ")]
    [DataRow(true, false, null, "VIP: Not VIP")]
    [DataRow(false, false, 30, "VIP: Not VIP")]
    [DataRow(false, true, null, "VIP: Active")]
    public async Task BothViewsSayWhetherTheAccountIsVip(bool approvalCard, bool active, int? endsInDays, string expected)
    {
        DateTimeOffset? until = endsInDays is { } days ? DateTimeOffset.UtcNow.AddDays(days) : null;

        var text = await ViewTextAsync(Account("Current", new(Vip: new(active, until))), approvalCard);

        // A date follows only the wordings that lead into one.
        StringAssert.Contains(text, expected.EndsWith(' ') ? expected + At(until!.Value) : expected);
    }

    [TestMethod]
    public async Task VipNotReportedIsUnknown() =>
        StringAssert.Contains(await ViewTextAsync(Account("Current", new()), approvalCard: false), "VIP: Unknown");

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BothViewsShowHowOldTheObligationsAreBesideThem(bool approvalCard)
    {
        var made = DateTimeOffset.UtcNow.AddMinutes(-7).AddSeconds(-5);
        var account = Account("Current", new(OpenObligations: 2, ObligationLimit: 20, ObligationsObservedAtUtc: made)) with
        {
            Observation = new("Current", LastAttemptAtUtc: Observed, Provenance: "account-snapshot")
        };

        var text = await ViewTextAsync(account, approvalCard);

        var local = made.ToLocalTime();
        StringAssert.Contains(text, Regex.Replace(
            $"Open obligations: 2 of 20. Observed 7 min ago, at {local:G} (UTC{local:zzz}).", @"\s+", " "));
        StringAssert.Contains(text, $"Last refresh attempt {At(Observed)}.");
        StringAssert.Contains(text, "use the refresh action in the provider’s admin interface if available.");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UndatedObligationsFromAnOlderSourceKeepTheirCounts(bool approvalCard)
    {
        // The snapshot's own read time never stands in for the time of the count.
        var account = Account("Current", new(OpenObligations: 2, ObligationLimit: 20));

        var text = await ViewTextAsync(account, approvalCard);

        StringAssert.Contains(text, "Open obligations: 2 of 20. Observation time unknown.");
        Assert.IsFalse(text.Contains("use the refresh action", StringComparison.Ordinal), text);
    }

    [TestMethod]
    public async Task ATimeWellInTheFutureIsNotBelievedAndAFailedReadIsSaidApart()
    {
        var account = Account("Stale", new(
            OpenObligations: 2, ObligationLimit: 20, ObligationsObservedAtUtc: DateTimeOffset.UtcNow.AddHours(1))) with
        {
            Observation = new("Stale", LastAttemptAtUtc: Observed, LastErrorCode: "snapshot-unavailable")
        };

        var text = await ViewTextAsync(account, approvalCard: false);

        StringAssert.Contains(text, "Open obligations: 2 of 20. Observation time unknown.");
        StringAssert.Contains(text, $"Last refresh failed {At(Observed)} (snapshot-unavailable)");
        Assert.IsFalse(text.Contains("Last refresh attempt", StringComparison.Ordinal), text);
    }

    [TestMethod]
    [DataRow("HomeAddress", true, "is trusted: it uses your home address.")]
    [DataRow("NotTrusted", false, "is not trusted.")]
    [DataRow("SharedGateway", false, "that outside visitors may share")]
    public async Task TheLinkSettingsSayWhetherThisBrowserIsTrusted(string reason, bool trusted, string expected)
    {
        var server = new Server
        {
            Rules = new("", [], trusted, new(trusted, "203.0.113.9", reason), [new("Example source", "203.0.113.9")])
        };
        await using var context = NewContext(server);

        var cut = context.Render<ProviderBrowserLinkSettingsPanel>();

        cut.WaitForAssertion(() => StringAssert.Contains(Text(cut.Find("[data-browser-status]")), expected));
        StringAssert.Contains(Text(cut.Find("[data-home-addresses]")), "203.0.113.9 (from Example source)");
    }

    private static async Task<string> ViewTextAsync(ProviderAccountResponse account, bool approvalCard)
    {
        if (!approvalCard)
        {
            return await SourcesTextAsync(new("Available", [account]));
        }

        await using var context = NewContext(new Server { Copy = new("Matched", account) });
        var cut = context.Render<ProviderApprovalPanel>(parameters => parameters.Add(panel => panel.RequestId, Guid.NewGuid()));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Example source account"));
        return Text(cut.Find("[data-copy-account]"));
    }

    [TestMethod]
    public async Task EveryShortenedListIsDisclosed()
    {
        var account = Account("Current", new(
            Warnings: [new("w-1", "Example warning.")], WarningsNotShown: 3)) with { SourcesNotShown = 2 };

        var text = await SourcesTextAsync(new("Available", [account], NotShown: 50));

        StringAssert.Contains(text, "(2 more not shown)");
        StringAssert.Contains(text, "3 more not shown.");
        StringAssert.Contains(text, "50 more account(s) not shown.");
    }

    [TestMethod]
    public async Task ASourceThatReportsNoAccountsShowsNothing()
    {
        Assert.AreEqual("", await SourcesTextAsync(new("NotSupported", [])));
    }

    private static async Task<string> SourcesTextAsync(ProviderAccountsResponse response)
    {
        var server = new Server { Accounts = response };
        await using var context = NewContext(server);
        var cut = context.Render<ProviderAccountsPanel>(parameters => parameters.Add(panel => panel.ProviderId, Guid.NewGuid()));
        cut.WaitForAssertion(() => Assert.IsTrue(server.Answered));
        if (response.State != "NotSupported")
        {
            cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Account information"));
        }

        return string.Join(" ", cut.Nodes.Select(Text)).Trim();
    }

    private static string At(DateTimeOffset at) =>
        Regex.Replace(at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), @"\s+", " ");

    private static string Text(AngleSharp.Dom.INode node) => Regex.Replace(node.TextContent, @"\s+", " ");

    private static ProviderAccountResponse Account(
        string state, ProviderAccountFactsResponse? facts, long? staleAfter = null) => new(
        "acct-3f9c", "Example source account", ["Example indexer"], 0, true,
        new(state, state is "Current" or "Stale" ? Observed : null, StaleAfterSeconds: staleAfter),
        facts, new(1, 5, 0, Observed));

    private static BunitContext NewContext(Server server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var http = new HttpClient(server) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new ExternalProviderApiClient(http, antiforgery));
        context.Services.AddSingleton(new ProviderApprovalApiClient(http, antiforgery));
        context.Services.AddSingleton(new ProviderInteractionsApiClient(http, antiforgery));
        context.Services.AddSingleton(new AdminRequestsApiClient(http, antiforgery));
        context.Services.AddSingleton(new MediaAssetsApiClient(http, antiforgery));
        context.Render<MudBlazor.MudPopoverProvider>();
        return context;
    }

    private sealed class Server : HttpMessageHandler
    {
        public ProviderBrowserLinkRulesResponse Rules { get; init; } = new("", []);

        public ProviderCopyAccountResponse Copy { get; init; } = new("None");

        public ProviderAccountsResponse Accounts { get; init; } = new("NotSupported", []);

        public bool Answered { get; private set; }

        public int AccountReads { get; private set; }

        public Task HoldCards { get; set; } = Task.CompletedTask;

        private readonly ProviderApprovalResponse offer = Offer();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            object body;
            if (path.EndsWith("/account", StringComparison.Ordinal))
            {
                AccountReads++;
                body = Copy;
            }
            else if (path.EndsWith("/browser-links", StringComparison.Ordinal))
            {
                body = Rules;
            }
            else if (path.EndsWith("/accounts", StringComparison.Ordinal))
            {
                body = Accounts;
            }
            else
            {
                await HoldCards;
                body = new ProviderApprovalsResponse([offer], []);
            }

            Answered = true;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType()) };
        }

        private static ProviderApprovalResponse Offer() => new(
            Guid.NewGuid(), Guid.NewGuid(), "Example Source", "awaiting-approval", "Choose how this copy may be downloaded.",
            "offer-1", Confirmation,
            [new("when-free", "Approve when eligible", false, "None", null, [], null)],
            null, null, null, true, null, false);
    }
}
