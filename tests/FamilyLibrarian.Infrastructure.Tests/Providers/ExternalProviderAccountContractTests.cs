using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Infrastructure.Providers;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

/// <summary>
/// Reading a provider's <c>GET /accounts</c> (docs/04 §8d): only the agreed fields, unknown rather than zero, nothing that
/// looks like an address or sign-in, and every shortened list disclosed. Also how long an answer is held.
/// </summary>
[TestClass]
public sealed class ExternalProviderAccountContractTests
{
    private static readonly DateTimeOffset Observed = new(2026, 12, 4, 15, 2, 11, TimeSpan.Zero);

    [TestMethod]
    public async Task TheReadIsAnAuthenticatedGetOfAccounts()
    {
        var handler = new Handler(Fixture("current"));

        await new ExternalProviderClient(new Factory(handler)).GetAccountsAsync(
            "http://example-source.test/base", "example-key", CancellationToken.None);

        Assert.AreEqual(HttpMethod.Get, handler.Request!.Method);
        Assert.AreEqual("http://example-source.test/base/accounts", handler.Request.RequestUri!.ToString());
        Assert.AreEqual("Bearer example-key", handler.Request.Headers.Authorization!.ToString());
    }

    [TestMethod]
    public async Task CurrentFactsKeepTheProvidersOwnTimes()
    {
        var list = await ReadAsync(Fixture("current"));
        var account = list.Accounts.Single();

        Assert.AreEqual(ProviderAccountObservationState.Current, account.Observation.State);
        Assert.AreEqual(Observed, account.Observation.ObservedAtUtc);
        Assert.AreEqual(3600, account.Observation.StaleAfterSeconds);
        Assert.IsTrue(account.Facts!.RatioUnbounded);
        Assert.IsNull(account.Facts.Ratio);
        Assert.AreEqual(0, account.Facts.DownloadedBytes);
        Assert.AreEqual(9, account.Facts.FreeDownloadAllowances);
        Assert.AreEqual(20, account.Facts.ObligationLimit);
        Assert.IsTrue(account.Facts.SessionValid);
        Assert.IsEmpty(account.Facts.Warnings!);
        Assert.AreEqual(1, account.Capacity!.PendingApprovals);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 4, 15, 5, 0, TimeSpan.Zero), account.Capacity.ObservedAtUtc);
        Assert.IsTrue(account.SourcesVerified);
        Assert.AreEqual(0, list.NotShown);
    }

    [TestMethod]
    public async Task StaleFactsStayWithTheirOldTimeAndWhatWasNotReportedStaysUnknown()
    {
        var account = (await ReadAsync(Fixture("stale"))).Accounts.Single();

        Assert.AreEqual(ProviderAccountObservationState.Stale, account.Observation.State);
        Assert.AreEqual(Observed.AddHours(-2), account.Observation.ObservedAtUtc);
        Assert.AreEqual("account-service-unreachable", account.Observation.LastErrorCode);
        Assert.AreEqual(9469, account.Facts!.BonusPoints);
        Assert.IsNull(account.Facts.FreeDownloadAllowances);
        Assert.IsNull(account.Facts.SessionValid);
        Assert.IsNull(account.Facts.Warnings);
    }

    [TestMethod]
    public async Task FactsAreIgnoredWithoutAUsableObservation()
    {
        var unavailable = (await ReadAsync(Fixture("unavailable"))).Accounts.Single();
        var notConfigured = (await ReadAsync(Fixture("not-configured"))).Accounts.Single();

        Assert.IsNull(unavailable.Facts);
        Assert.IsNull(unavailable.Capacity);
        Assert.IsFalse(unavailable.SourcesVerified, "No list of sources was sent.");
        Assert.AreEqual(ProviderAccountObservationState.NotConfigured, notConfigured.Observation.State);
        Assert.IsNull(notConfigured.Facts);
        Assert.AreEqual(3, notConfigured.Capacity!.PendingApprovals);
        Assert.AreEqual(1, notConfigured.Capacity.UncertainSubmissions);
    }

    [TestMethod]
    public async Task ShortenedListsAreCounted()
    {
        var list = await ReadAsync(Fixture("truncated"));
        var account = list.Accounts.Single();

        Assert.AreEqual(50, list.NotShown);
        Assert.IsTrue(list.CountVerified);
        Assert.AreEqual(2, account.SourcesNotShown);
        Assert.HasCount(5, account.Facts!.Warnings!);
        Assert.AreEqual(3, account.Facts.WarningsNotShown);
    }

    [TestMethod]
    public async Task MoreThanFiftyAccountsAreCutAndCounted()
    {
        var accounts = Enumerable.Range(0, 53)
            .Select(index => $$"""{"accountId":"acct-{{index}}","sources":[]}""");

        var list = await ReadAsync($$"""{"total":53,"accounts":[{{string.Join(',', accounts)}}]}""");

        Assert.HasCount(50, list.Accounts);
        Assert.AreEqual(3, list.NotShown);
    }

    [TestMethod]
    [DataRow("\"5\"")]
    [DataRow("true")]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow("1e400")]
    [DataRow("99999999999999999999")]
    [DataRow("{}")]
    public async Task AValueThatIsNotACountIsUnknown(string value)
    {
        var account = (await ReadAsync(Edit(account =>
        {
            account["facts"]!["bonusPoints"] = JsonNode.Parse(value);
            account["facts"]!["obligations"]!["openCount"] = JsonNode.Parse(value);
            account["capacity"]!["pendingApprovals"] = JsonNode.Parse(value);
        }))).Accounts.Single();

        Assert.IsNull(account.Facts!.BonusPoints);
        Assert.IsNull(account.Facts.OpenObligations);
        Assert.IsNull(account.Capacity!.PendingApprovals);
        Assert.AreEqual(5, account.Capacity.PendingApprovalLimit, "The rest of the entry stands.");
    }

    [TestMethod]
    public async Task TheObligationsTimeIsReadApartFromTheObservationTime()
    {
        var account = (await ReadAsync(Edit(account =>
            account["facts"]!["obligations"]!["observedAt"] = "2026-12-04T14:40:00Z"))).Accounts.Single();

        Assert.AreEqual(new DateTimeOffset(2026, 12, 4, 14, 40, 0, TimeSpan.Zero), account.Facts!.ObligationsObservedAtUtc);
        Assert.AreEqual(Observed, account.Observation.ObservedAtUtc);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("\"yesterday\"")]
    [DataRow("1796604905")]
    [DataRow("{}")]
    public async Task AMissingOrUnreadableObligationsTimeIsUnknownAndTheCountsStand(string? value)
    {
        var account = (await ReadAsync(Edit(account =>
        {
            if (value is not null)
            {
                account["facts"]!["obligations"]!["observedAt"] = JsonNode.Parse(value);
            }
        }))).Accounts.Single();

        Assert.IsNull(account.Facts!.ObligationsObservedAtUtc);
        Assert.AreEqual(20, account.Facts.ObligationLimit);
        Assert.IsNotNull(account.Facts.OpenObligations);
    }

    [TestMethod]
    [DataRow("203.0.113.9", "203.0.113.9")]
    [DataRow("2001:db8::9", "2001:db8::9")]
    [DataRow("192.168.1.9", null)]
    [DataRow("10.0.0.9", null)]
    [DataRow("172.20.0.9", null)]
    [DataRow("100.64.0.9", null)]
    [DataRow("169.254.0.9", null)]
    [DataRow("127.0.0.1", null)]
    [DataRow("224.0.0.1", null)]
    [DataRow("0.0.0.0", null)]
    [DataRow("fd00::9", null)]
    [DataRow("fe80::9", null)]
    [DataRow("::ffff:203.0.113.9", null)]
    [DataRow("1", null)]
    [DataRow("203.0.113.0/24", null)]
    [DataRow("home.example.test", null)]
    public async Task OnlyOnePublicAddressInItsUsualFormIsReadAsHome(string sent, string? expected)
    {
        var account = (await ReadAsync(Edit(account => account["facts"]!["homeAddress"] = sent))).Accounts.Single();

        Assert.AreEqual(expected, account.Facts!.HomeAddress);
    }

    [TestMethod]
    [DataRow("""{"active":true,"until":"2027-01-31T00:00:00Z"}""", true, "2027-01-31T00:00:00.0000000+00:00")]
    [DataRow("""{"active":false,"until":"not a time"}""", false, null)]
    [DataRow("""{"active":"yes","until":"2027-01-31T00:00:00Z"}""", null, null)]
    [DataRow("""{"until":"2027-01-31T00:00:00Z"}""", null, null)]
    [DataRow("true", null, null)]
    public async Task VipStandingIsReadOnlyWithAYesOrNo(string sent, bool? active, string? until)
    {
        var account = (await ReadAsync(Edit(account => account["facts"]!["vip"] = JsonNode.Parse(sent))))
            .Accounts.Single();

        Assert.AreEqual(active, account.Facts!.Vip?.Active);
        Assert.AreEqual(until, account.Facts.Vip?.UntilUtc?.ToString("O", CultureInfo.InvariantCulture));
    }

    [TestMethod]
    [DataRow("-0.5", false)]
    [DataRow("1e400", false)]
    [DataRow("\"2\"", false)]
    [DataRow("2", true)]
    public async Task AnImpossibleOrContradictoryRatioIsUnknown(string ratio, bool unbounded)
    {
        var facts = (await ReadAsync(Edit(account =>
        {
            account["facts"]!["ratio"] = JsonNode.Parse(ratio);
            account["facts"]!["ratioUnbounded"] = unbounded;
        }))).Accounts.Single().Facts!;

        Assert.IsNull(facts.Ratio);
        Assert.IsFalse(facts.RatioUnbounded);
    }

    [TestMethod]
    public async Task AddressesSignInsAndUnnamedKeysNeverGetThrough()
    {
        var account = (await ReadAsync(Edit(account =>
        {
            account["label"] = "https://user:secret@example.invalid";
            account["sources"] = new JsonArray("Example indexer", "user@example.invalid");
            account["observation"]!["provenance"] = "https://example.invalid/secret";
            account["facts"]!["username"] = "secret-user";
            account["facts"]!["warnings"] = new JsonArray(
                new JsonObject { ["code"] = "w", ["message"] = "See www.example.invalid/secret" },
                new JsonObject { ["message"] = "Plain\u0007 words." });
        }))).Accounts.Single();

        Assert.IsNull(account.Label);
        Assert.AreEqual("Example indexer", account.Sources.Single());
        Assert.AreEqual(1, account.SourcesNotShown, "A withheld name is still counted.");
        Assert.IsNull(account.Observation.Provenance);
        Assert.AreEqual("Plain words.", account.Facts!.Warnings!.Single().Message);
        Assert.AreEqual(1, account.Facts.WarningsNotShown, "A withheld warning is still counted.");
        Assert.IsFalse(account.ToString().Contains("secret", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AnUnrecognisedStateIsUnavailable()
    {
        var account = (await ReadAsync(Edit(account => account["observation"]!["state"] = "fresh"))).Accounts.Single();

        Assert.AreEqual(ProviderAccountObservationState.Unavailable, account.Observation.State);
        Assert.IsNull(account.Facts);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("0")]
    [DataRow("\"1\"")]
    public async Task ATotalThatCannotBeRightIsNotTrusted(string total)
    {
        var root = (JsonObject)JsonNode.Parse(Fixture("current"))!;
        if (total == "missing") root.Remove("total");
        else root["total"] = JsonNode.Parse(total);

        Assert.IsFalse((await ReadAsync(root.ToJsonString())).CountVerified);
    }

    [TestMethod]
    public async Task AnEntryWithoutAnIdOrRepeatingOneIsCountedAsNotShown()
    {
        var list = await ReadAsync(
            """{"total":3,"accounts":[{"accountId":"a"},{"accountId":"a"},{"label":"No id"}]}""");

        Assert.HasCount(1, list.Accounts);
        Assert.AreEqual(2, list.NotShown);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK, "not json")]
    [DataRow(HttpStatusCode.OK, "{\"total\":0}")]
    [DataRow(HttpStatusCode.OK, "{\"accounts\":[],\"accounts\":[]}")]
    public async Task AnAnswerThatCannotBeReadFails(HttpStatusCode status, string body) =>
        await Assert.ThrowsExactlyAsync<ExternalProviderProtocolException>(() => ReadAsync(body, status));

    [TestMethod]
    public async Task ARefusalFails() =>
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => ReadAsync("{}", HttpStatusCode.Unauthorized));

    [TestMethod]
    public async Task AJobStatusNamesItsAccountExactly()
    {
        var named = await StatusAsync(Fixture("job-status-account", prefix: ""));
        var mixedCase = await StatusAsync("""{"state":"waiting","accountId":"Acct-3F9C"}""");
        var longest = await StatusAsync($$"""{"state":"waiting","accountId":"{{new string('a', 128)}}"}""");

        Assert.AreEqual("acct-3f9c", named.AccountId);
        Assert.AreEqual("Acct-3F9C", mixedCase.AccountId);
        Assert.AreEqual(128, longest.AccountId!.Length);
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("5")]
    [DataRow("{}")]
    [DataRow("\"\"")]
    [DataRow("\"acct 1\"")]
    [DataRow("\"https://example.invalid/a\"")]
    public async Task AnUnusableAccountIdIsNoIdAndTheRestOfTheStatusStands(string value)
    {
        var status = await StatusAsync($$"""{"state":"waiting","phase":"held","accountId":{{value}}}""");

        Assert.IsNull(status.AccountId);
        Assert.AreEqual("held", status.Phase);
    }

    [TestMethod]
    public async Task AnOverlongIdIsRefusedNotCutAndAnOlderProviderSendsNone()
    {
        var overlong = await StatusAsync($$"""{"state":"waiting","accountId":"{{new string('a', 129)}}"}""");
        var older = await StatusAsync(Fixture("job-status-without-account", prefix: ""));

        Assert.IsNull(overlong.AccountId);
        Assert.IsNull(older.AccountId);
    }

    [TestMethod]
    public async Task ARepeatedAccountIdIsRememberedEvenPastTheRowsKept()
    {
        var rows = Enumerable.Range(0, 51).Select(index => $$"""{"accountId":"acct-{{index}}"}""")
            .Append("""{"accountId":"acct-7"}""").Append("""{"accountId":"ACCT-8"}""");

        var list = await ReadAsync($$"""{"total":53,"accounts":[{{string.Join(',', rows)}}]}""");

        Assert.AreEqual("acct-7", list.RepeatedIds!.Single(), "Ids differing only in case are different accounts.");
    }

    [TestMethod]
    public async Task AnAnswerIsHeldForSixtySecondsForEachProvider()
    {
        var cache = new ProviderAccountCache();
        var now = Observed;
        var reads = 0;
        Task<ProviderAccountList?> Get(Guid provider, string connection = "a") => cache.GetAsync(
            provider, connection, () => now,
            () => Task.FromResult<ProviderAccountList?>(new([], ++reads, true)), CancellationToken.None);
        var first = Guid.NewGuid();

        Assert.AreEqual(1, (await Get(first))!.NotShown);
        now = Observed.AddSeconds(59);
        Assert.AreEqual(1, (await Get(first))!.NotShown);
        Assert.AreEqual(2, (await Get(Guid.NewGuid()))!.NotShown, "Another provider has its own.");
        now = Observed.AddSeconds(60);
        Assert.AreEqual(3, (await Get(first))!.NotShown);
        Assert.AreEqual(4, (await Get(first, "b"))!.NotShown, "A changed address or key is read afresh.");
    }

    [TestMethod]
    public async Task AFailureReplacesEarlierFactsAndIsItselfHeldBriefly()
    {
        var cache = new ProviderAccountCache();
        var provider = Guid.NewGuid();
        var now = Observed;
        ProviderAccountList? next = new([], 0, true);
        var reads = 0;
        Task<ProviderAccountList?> Get() => cache.GetAsync(
            provider, "a", () => now, () => { reads++; return Task.FromResult(next); }, CancellationToken.None);

        Assert.IsNotNull(await Get());
        next = null;
        now = Observed.AddSeconds(61);
        Assert.IsNull(await Get(), "Last-known facts are not shown past their time.");
        next = new([], 0, true);
        Assert.IsNull(await Get());
        now = Observed.AddSeconds(122);
        Assert.IsNotNull(await Get());
        Assert.AreEqual(3, reads);
    }

    [TestMethod]
    public async Task AnAbandonedReadIsNotHeld()
    {
        var cache = new ProviderAccountCache();
        var provider = Guid.NewGuid();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => cache.GetAsync(
            provider, "a", () => Observed, () => throw new OperationCanceledException(), CancellationToken.None));

        var after = await cache.GetAsync(
            provider, "a", () => Observed,
            () => Task.FromResult<ProviderAccountList?>(new([], 0, true)), CancellationToken.None);

        Assert.IsNotNull(after);
    }

    private static string Fixture(string name, string prefix = "accounts-") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Providers", "Fixtures", $"{prefix}{name}.json"));

    private static Task<ExternalProviderJobStatus> StatusAsync(string body) =>
        new ExternalProviderClient(new Factory(new Handler(body)))
            .GetAcquireStatusAsync("http://example-source.test", null, "job-91", CancellationToken.None);

    private static string Edit(Action<JsonObject> change)
    {
        var root = (JsonObject)JsonNode.Parse(Fixture("current"))!;
        change((JsonObject)root["accounts"]![0]!);
        return root.ToJsonString();
    }

    private static Task<ProviderAccountList> ReadAsync(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new ExternalProviderClient(new Factory(new Handler(body, status)))
            .GetAccountsAsync("http://example-source.test", null, CancellationToken.None);

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
