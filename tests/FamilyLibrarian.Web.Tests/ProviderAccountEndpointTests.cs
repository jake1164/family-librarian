using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// A source's account information: read only when the source declares it, only for an administrator, tied to a waiting
/// copy only when that is certain, and never a condition of approving anything.
/// </summary>
[TestClass]
public sealed class ProviderAccountEndpointTests
{
    private const string Summary = "Example indexer · torrent · 3 seeders";

    [TestMethod]
    public async Task ASourceThatDoesNotDeclareTheFeatureIsNeverAsked()
    {
        await using var scenario = await StartAsync(declare: false);

        var accounts = await AccountsAsync(scenario);
        var copy = await CopyAccountAsync(scenario);

        Assert.AreEqual("NotSupported", accounts.State);
        Assert.AreEqual("None", copy.State);
        Assert.AreEqual(0, scenario.Client.AccountCalls);
    }

    [TestMethod]
    public async Task ADisabledSourceIsNeverAsked()
    {
        await using var scenario = await StartAsync();
        var provider = await SupervisedSetup.ProviderAsync(scenario.Harness);
        (await scenario.Harness.Admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled",
            new SetExternalProviderEnabledRequest(false))).EnsureSuccessStatusCode();

        Assert.AreEqual("NotSupported", (await AccountsAsync(scenario)).State);
        Assert.AreEqual(0, scenario.Client.AccountCalls);
    }

    [TestMethod]
    public async Task AnAdministratorSeesTheAccountsAndTheCopysAccountFromOneRead()
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new ProviderAccountList(
            [Account("acct-1", "Example indexer"), Account("acct-2", "Another indexer")], 0, true);
        await ReportAsync(scenario, "acct-1");

        var accounts = await AccountsAsync(scenario);
        var copy = await CopyAccountAsync(scenario);

        Assert.AreEqual("Available", accounts.State);
        Assert.HasCount(2, accounts.Accounts);
        Assert.AreEqual(1, accounts.Accounts[0].Capacity!.PendingApprovals);
        Assert.AreEqual("NotConfigured", accounts.Accounts[0].Observation.State);
        Assert.AreEqual("Matched", copy.State);
        Assert.AreEqual("acct-1", copy.Account!.AccountId);
        Assert.AreEqual(1, scenario.Client.AccountCalls, "Both reads came from the one held answer.");
    }

    [TestMethod]
    public async Task TheObligationsTimeReachesBothViews()
    {
        var made = new DateTimeOffset(2026, 12, 4, 14, 40, 0, TimeSpan.Zero);
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new(
            [Account("acct-1", "Example indexer") with
            {
                Observation = new ProviderAccountObservation(ProviderAccountObservationState.Current),
                Facts = new ProviderAccountFacts(OpenObligations: 2, ObligationLimit: 20, ObligationsObservedAtUtc: made,
                    Vip: new ProviderAccountVip(true, made))
            }], 0, true);
        await ReportAsync(scenario, "acct-1");

        Assert.AreEqual(made, (await AccountsAsync(scenario)).Accounts.Single().Facts!.ObligationsObservedAtUtc);
        var copy = (await CopyAccountAsync(scenario)).Account!.Facts!;
        Assert.AreEqual(made, copy.ObligationsObservedAtUtc);
        Assert.AreEqual(new ProviderAccountVipResponse(true, made), copy.Vip);
    }

    [TestMethod]
    public async Task ASourceNameCutToAnothersNameDoesNotChooseTheAccount()
    {
        // A summary keeps 60 characters of a name, which here is the whole name of a different source.
        var shorter = new string('x', 60);
        await using var scenario = await StartAsync(summary: $"{shorter} · torrent");
        scenario.Client.Accounts = () => new(
            [Account("acct-short", shorter), Account("acct-long", shorter + " second")], 0, true);

        var before = await CopyAccountAsync(scenario);
        await ReportAsync(scenario, "acct-long");
        var after = await CopyAccountAsync(scenario);

        Assert.AreEqual("None", before.State, "Without an id the name decides nothing.");
        Assert.AreEqual("acct-long", after.Account!.AccountId);
    }

    [TestMethod]
    public async Task ARenamedSourceStillFindsItsAccount()
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new([Account("acct-1", "Renamed since the search")], 0, true);
        await ReportAsync(scenario, "acct-1");

        Assert.AreEqual("acct-1", (await CopyAccountAsync(scenario)).Account!.AccountId);
    }

    [TestMethod]
    public async Task AShortenedListStillSuppliesTheRowItHolds()
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new(
            [Account("acct-1", "Example indexer") with { SourcesNotShown = 9, SourcesVerified = false }], 40, false);
        await ReportAsync(scenario, "acct-1");

        Assert.AreEqual("Matched", (await CopyAccountAsync(scenario)).State);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("other-case")]
    [DataRow("duplicated-row")]
    [DataRow("repeated-id")]
    public async Task AnIdThatIsNotExactlyOneRowShowsNothing(string fault)
    {
        await using var scenario = await StartAsync();
        var mine = Account("acct-1", "Example indexer");
        scenario.Client.Accounts = () => fault switch
        {
            "missing" => new([Account("acct-2", "Example indexer")], 3, true),
            "other-case" => new([Account("ACCT-1", "Example indexer")], 0, true),
            "duplicated-row" => new([mine, mine], 0, true),
            _ => new([mine], 1, true, ["acct-1"])
        };
        await ReportAsync(scenario, "acct-1");

        var copy = await CopyAccountAsync(scenario);

        Assert.AreEqual("Unmatched", copy.State);
        Assert.IsNull(copy.Account);
    }

    [TestMethod]
    public async Task AnOlderSourceThatNamesNoAccountShowsNothingAndApprovalIsUnchanged()
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new([Account("acct-1", "Example indexer")], 0, true);
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);

        var offered = (await scenario.GetAsync()).Approvals.Single();
        var copy = await CopyAccountAsync(scenario);
        var approved = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual("None", copy.State);
        Assert.AreEqual(0, scenario.Client.AccountCalls);
        Assert.IsTrue(offered.CanApprove);
        Assert.AreEqual(HttpStatusCode.OK, approved.Status);
    }

    [TestMethod]
    [DataRow("poll")]
    [DataRow("card-read")]
    public async Task TheAccountFollowsTheLatestStatus(string how)
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new([Account("acct-1", "One"), Account("acct-2", "Two")], 0, true);
        await ReportAsync(scenario, "acct-1");

        // Moved to another account, then to none, learned by a poll or by the card's own read before any poll.
        foreach (var next in new[] { "acct-2", null })
        {
            scenario.Client.StatusOverride = id => Status(id, next);
            if (how == "poll")
            {
                await scenario.PollAsync();
            }
            else
            {
                await scenario.GetAsync();
            }

            Assert.AreEqual(next, (await scenario.ReloadJobAsync()).ProviderAccountId);
            Assert.AreEqual(next, (await CopyAccountAsync(scenario)).Account?.AccountId);
        }
    }

    [TestMethod]
    public async Task AFailedStatusReadKeepsWhatTheLastAcceptedStatusSaid()
    {
        await using var scenario = await StartAsync();
        await ReportAsync(scenario, "acct-1");
        scenario.Client.StatusOverride = _ => throw new HttpRequestException("unreachable");

        await scenario.PollAsync();
        await scenario.GetAsync();

        Assert.AreEqual("acct-1", (await scenario.ReloadJobAsync()).ProviderAccountId);
    }

    [TestMethod]
    public async Task AnApprovalAnswerAlsoSetsTheAccount()
    {
        await using var scenario = await StartAsync();
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.OnApprove = _ => new ProviderApprovalResult(
            ProviderApprovalResultKind.Applied, ApprovalScenario.Approved("job") with { AccountId = "acct-9" });

        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual("acct-9", (await scenario.ReloadJobAsync()).ProviderAccountId);
    }

    [TestMethod]
    public async Task AnotherRegistrationsAccountsAreNeverUsed()
    {
        await using var scenario = await StartAsync();
        var mine = await SupervisedSetup.ProviderAsync(scenario.Harness);
        (await scenario.Harness.Admin.PostAsJsonAsync("/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("other-source", "Other Source", "http://other-source.test")))
            .EnsureSuccessStatusCode();
        // Only the other registration knows the id.
        scenario.Client.Accounts = () => scenario.Client.AccountReads[^1] == mine.BaseUrl
            ? new([Account("acct-2", "Example indexer")], 0, true)
            : new([Account("acct-1", "Example indexer")], 0, true);
        await ReportAsync(scenario, "acct-1");

        var copy = await CopyAccountAsync(scenario);

        Assert.AreEqual("Unmatched", copy.State);
        Assert.IsTrue(scenario.Client.AccountReads.All(url => url == mine.BaseUrl));
    }

    [TestMethod]
    public async Task AReplacedInstanceDoesNotAnswerForTheEarlierOnesJob()
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => new([Account("acct-1", "Example indexer")], 0, true);
        await ReportAsync(scenario, "acct-1");
        scenario.Client.ManifestInstanceId = "instance-b";
        var provider = await SupervisedSetup.ProviderAsync(scenario.Harness);
        (await scenario.Harness.Admin.PostAsync($"/api/v1/admin/external-providers/{provider.Id}/test", null))
            .EnsureSuccessStatusCode();

        var copy = await CopyAccountAsync(scenario);

        Assert.AreEqual("Unmatched", copy.State);
        Assert.AreEqual(0, scenario.Client.AccountCalls);
    }

    [TestMethod]
    public async Task AFailedReadIsReportedAndChangesNothingAboutApproval()
    {
        await using var scenario = await StartAsync();
        scenario.Client.Accounts = () => throw new HttpRequestException("unreachable");
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        scenario.Client.StatusOverride = id => Status(id, "acct-1");

        await scenario.GetAsync();
        var accounts = await AccountsAsync(scenario);
        var copy = await CopyAccountAsync(scenario);
        var offered = (await scenario.GetAsync()).Approvals.Single();
        var approved = await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        Assert.AreEqual("Unavailable", accounts.State);
        Assert.IsEmpty(accounts.Accounts);
        Assert.AreEqual("Unavailable", copy.State);
        Assert.IsTrue(offered.CanApprove);
        Assert.AreEqual(HttpStatusCode.OK, approved.Status);
        Assert.AreEqual(1, scenario.Client.AccountCalls, "A failure is held too, so a down source is not asked again at once.");
    }

    [TestMethod]
    public async Task NobodyButAnAdministratorCanReadAccounts()
    {
        await using var scenario = await StartAsync();
        var provider = await SupervisedSetup.ProviderAsync(scenario.Harness);
        string[] paths =
        [
            $"/api/v1/admin/external-providers/{provider.Id}/accounts",
            $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/account"
        ];
        using var member = scenario.Harness.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var path in paths)
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await member.GetAsync(path)).StatusCode, path);
        }

        (await member.PostAsJsonAsync("/api/auth/login", new LoginRequest
            { Email = WebTestFixture.UserEmail, Password = WebTestFixture.UserPassword })).EnsureSuccessStatusCode();
        foreach (var path in paths)
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, (await member.GetAsync(path)).StatusCode, path);
        }

        Assert.AreEqual(0, scenario.Client.AccountCalls);
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await scenario.Harness.Admin.GetAsync($"/api/v1/admin/external-providers/{Guid.NewGuid()}/accounts")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await scenario.Harness.Admin.GetAsync($"/api/v1/admin/requests/provider-interactions/{Guid.NewGuid()}/account")).StatusCode);
    }

    /// <summary>A copy waiting for approval, from a source that reports accounts unless told otherwise.</summary>
    private static async Task<ApprovalScenario> StartAsync(bool declare = true, string summary = Summary)
    {
        var scenario = await ApprovalScenario.CreateAsync();
        scenario.SourceSummary = summary;
        scenario.Client.ManifestInstanceId = "instance-a";
        await scenario.RequestSupervisedCopyAsync();
        if (declare)
        {
            scenario.Client.Features = ["fallback-search", "approval-control", "account-readiness"];
            var provider = await SupervisedSetup.ProviderAsync(scenario.Harness);
            (await scenario.Harness.Admin.PostAsync($"/api/v1/admin/external-providers/{provider.Id}/test", null))
                .EnsureSuccessStatusCode();
        }

        return scenario;
    }

    private static ExternalProviderJobStatus Status(string jobId, string? accountId) =>
        ApprovalScenario.Offering(jobId, "offer-1", null, [ApprovalScenario.Free]) with { AccountId = accountId };

    /// <summary>The source puts the waiting job in this account, and a poll hears of it.</summary>
    private static async Task ReportAsync(ApprovalScenario scenario, string accountId)
    {
        scenario.Client.StatusOverride = id => Status(id, accountId);
        await scenario.PollAsync();
        Assert.AreEqual(accountId, (await scenario.ReloadJobAsync()).ProviderAccountId);
    }

    private static ProviderAccount Account(string id, string source) => new(
        id, $"{source} account", [source], 0, true,
        new ProviderAccountObservation(ProviderAccountObservationState.NotConfigured), null,
        new ProviderAccountCapacity(1, 5, 0, DateTimeOffset.UtcNow));

    private static async Task<ProviderAccountsResponse> AccountsAsync(ApprovalScenario scenario)
    {
        var provider = await SupervisedSetup.ProviderAsync(scenario.Harness);
        return (await scenario.Harness.Admin.GetFromJsonAsync<ProviderAccountsResponse>(
            $"/api/v1/admin/external-providers/{provider.Id}/accounts"))!;
    }

    private static async Task<ProviderCopyAccountResponse> CopyAccountAsync(ApprovalScenario scenario) =>
        (await scenario.Harness.Admin.GetFromJsonAsync<ProviderCopyAccountResponse>(
            $"/api/v1/admin/requests/provider-interactions/{scenario.Job.Id}/account"))!;
}
