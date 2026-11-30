using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

[TestClass]
public sealed class CwaSettingsServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 26, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task CombinedPublishingCheckPreservesSftpTrustRequirements()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new(false, "Trust the server first.", true, "SHA256:observed");
        var result = await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);
        Assert.IsTrue(result.Outcome.RequiresSftpHostKeyTrust);
        Assert.AreEqual("SHA256:observed", result.Outcome.SftpHostKeyFingerprint);
    }

    [TestMethod]
    public async Task KindleCanBeConfiguredAndEnabledWithoutIngestAndDisabledWithoutLosingCredentials()
    {
        var context = new TestContext();
        Assert.AreEqual(PublishingCommandOutcome.Success,
            (await context.Service.SetConnectionSettingsAsync("https://cwa.example.test/books", null, CancellationToken.None)).Outcome);
        await context.Service.SetEreaderSettingsAsync("kindle-service", "secret-password", CancellationToken.None);
        var enabled = await context.Service.SetEreaderEnabledAsync(true, CancellationToken.None);
        Assert.AreEqual(PublishingCommandOutcome.Success, enabled.Outcome);
        Assert.IsTrue(enabled.Status!.IsEreaderDeliveryEnabled);
        Assert.IsFalse(enabled.Status.IsEnabled);
        Assert.IsFalse(enabled.Status.IsIngestConfigured);
        Assert.AreEqual(true, enabled.Status.EreaderHealth!.Succeeded);
        StringAssert.Contains(enabled.Status.EreaderHealth.Message, "real-book check");
        Assert.AreEqual(0, context.SessionClient.Sends);

        var disabled = await context.Service.SetEreaderEnabledAsync(false, CancellationToken.None);
        Assert.IsFalse(disabled.Status!.IsEreaderDeliveryEnabled);
        Assert.IsTrue(disabled.Status.HasEreaderServiceAccountPassword);
        Assert.AreEqual("kindle-service", disabled.Status.EreaderServiceAccountUsername);
    }

    [TestMethod]
    public async Task KindleCannotEnableWithMissingSettingsOrFailedSignIn()
    {
        var context = new TestContext();
        Assert.AreEqual(PublishingCommandOutcome.Invalid,
            (await context.Service.SetEreaderEnabledAsync(true, CancellationToken.None)).Outcome);
        await context.Service.SetConnectionSettingsAsync("https://cwa.example.test", null, CancellationToken.None);
        await context.Service.SetEreaderSettingsAsync("kindle-service", "secret-password", CancellationToken.None);
        context.SessionClient.Succeeds = false;
        Assert.AreEqual(PublishingCommandOutcome.Invalid,
            (await context.Service.SetEreaderEnabledAsync(true, CancellationToken.None)).Outcome);
        var status = await context.Service.GetStatusAsync(CancellationToken.None);
        Assert.IsFalse(status.IsEreaderDeliveryEnabled);
        Assert.AreEqual(false, status.EreaderHealth!.Succeeded);
    }

    [TestMethod]
    public async Task CapabilityResultsAndSectionSavesRemainIndependent()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        await context.Service.SetOpdsSettingsAsync("catalog", "catalog-password", CancellationToken.None);
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);
        await context.Service.SetEreaderSettingsAsync("kindle-service", "kindle-password", CancellationToken.None);
        var tested = await context.Service.TestCapabilityAsync(CwaCapability.Ereader, CancellationToken.None);
        Assert.AreEqual(true, tested.Status.IngestHealth!.Succeeded);
        Assert.AreEqual(true, tested.Status.OpdsHealth!.Succeeded);
        Assert.AreEqual(true, tested.Status.EreaderHealth!.Succeeded);
        Assert.AreEqual(true, tested.Status.LastTestSucceeded, "Kindle setup must not interrupt already verified ebook publishing.");
        Assert.AreEqual("catalog", tested.Status.OpdsUsername);

        await context.Service.SetOpdsSettingsAsync("new-catalog", null, CancellationToken.None);
        var status = await context.Service.GetStatusAsync(CancellationToken.None);
        Assert.IsNull(status.OpdsHealth!.TestedAtUtc);
        Assert.AreEqual(true, status.IngestHealth!.Succeeded);
        Assert.AreEqual(true, status.EreaderHealth!.Succeeded);
        Assert.IsTrue(status.HasOpdsPassword, "A blank password preserves the stored secret.");
        Assert.AreEqual("kindle-service", status.EreaderServiceAccountUsername);

        await context.Service.SetConnectionSettingsAsync("https://different.example.test", null, CancellationToken.None);
        status = await context.Service.GetStatusAsync(CancellationToken.None);
        Assert.IsNull(status.OpdsHealth!.TestedAtUtc);
        Assert.IsNull(status.EreaderHealth!.TestedAtUtc);
        Assert.AreEqual(true, status.IngestHealth!.Succeeded);
    }

    [TestMethod]
    public async Task MissingOpdsIsNotReportedAsVerifiedAndOneSuccessfulProbeCannotEnablePublishing()
    {
        var context = new TestContext();
        var missing = await context.Service.TestCapabilityAsync(CwaCapability.Opds, CancellationToken.None);
        Assert.IsFalse(missing.Outcome.Succeeded);
        await context.SetLocalIngestAndOpdsAsync();
        var ingest = await context.Service.TestCapabilityAsync(CwaCapability.Ingest, CancellationToken.None);
        Assert.IsTrue(ingest.Outcome.Succeeded);
        Assert.IsNull(ingest.Status.LastTestSucceeded, "An ingest-only pass does not prove the combined publishing setup.");
        Assert.IsNull(ingest.Status.OpdsHealth!.TestedAtUtc);
    }

    [TestMethod]
    [DataRow("https://books.example.test/opds")]
    [DataRow("https://user:password@books.example.test")]
    [DataRow("file:///data/books")]
    [DataRow("https://books.example.test?token=secret")]
    public async Task SharedConnectionRejectsInvalidOrCredentialBearingAddresses(string address)
    {
        var context = new TestContext();
        Assert.AreEqual(PublishingCommandOutcome.Invalid,
            (await context.Service.SetConnectionSettingsAsync(address, null, CancellationToken.None)).Outcome);
        Assert.IsNull((await context.Service.GetStatusAsync(CancellationToken.None)).OpdsBaseUrl);
    }

    [TestMethod]
    public async Task EnablingWithoutAnyConfigurationIsRejected()
    {
        var context = new TestContext();

        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "local ingest path is required");
    }

    [TestMethod]
    public async Task EnablingWithAnIngestTransportButNoOpdsUrlIsRejected()
    {
        // docs/01 §12.1.1's known gap: a working ingest transport alone used to
        // be enough to enable CWA. Ownership lookup and post-ingest correlation
        // both depend on the OPDS connection independent of ingest transport.
        var context = new TestContext();
        await context.SetLocalIngestOnlyAsync();

        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "OPDS catalog URL is required");
    }

    [TestMethod]
    public async Task EnablingWithNoRecordedTestRunsItAndEnablesWhenItPasses()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");

        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Success, result.Outcome);
        Assert.IsTrue(result.Status!.IsEnabled);
        Assert.AreEqual(true, result.Status.LastTestSucceeded);
    }

    [TestMethod]
    public async Task CwaStaysOffWhenTheTurnOnTestFails()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(false, "The OPDS catalog is unreachable.");

        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "CWA stayed off");
        StringAssert.Contains(result.Error, "The OPDS catalog is unreachable.");
        Assert.IsFalse((await context.Service.GetStatusAsync(CancellationToken.None)).IsEnabled);
    }

    [TestMethod]
    public async Task EnablingAfterAPassingTestSucceeds()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);

        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Success, result.Outcome);
        Assert.IsTrue(result.Status!.IsEnabled);
    }

    [TestMethod]
    public async Task ChangingSettingsAfterAPassingTestInvalidatesItAndBlocksEnabling()
    {
        // CwaSettings.ResetTestResult() fires on every settings/secret mutation --
        // this proves the invariant is "a successful test for the *currently
        // saved* configuration," not a stale pass from before the last edit.
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);

        await context.SetLocalIngestAndOpdsAsync(localIngestPath: "/ingest-changed");
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(false, "The new path is missing.");

        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "The new path is missing.");
    }

    [TestMethod]
    public async Task TogglingEnabledWithoutOtherChangesDoesNotInvalidateAPassingTest()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);
        await context.Service.SetEnabledAsync(true, CancellationToken.None);

        await context.Service.SetEnabledAsync(false, CancellationToken.None);
        var result = await context.Service.SetEnabledAsync(true, CancellationToken.None);

        Assert.AreEqual(PublishingCommandOutcome.Success, result.Outcome);
    }

    [TestMethod]
    public async Task RequestReadinessIsRejectedWhenNeverEnabled()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);

        var error = await context.Service.GetRequestReadinessErrorAsync(CancellationToken.None);

        StringAssert.Contains(error, "CWA is not enabled");
    }

    [TestMethod]
    public async Task RequestReadinessSucceedsOnceEnabledWithAPassingTest()
    {
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);
        await context.Service.SetEnabledAsync(true, CancellationToken.None);

        var error = await context.Service.GetRequestReadinessErrorAsync(CancellationToken.None);

        Assert.IsNull(error);
    }

    [TestMethod]
    public async Task RequestReadinessIsRejectedAfterEnablingWhenSettingsChangeInvalidatesTheTest()
    {
        // Enabling doesn't lock settings: a later change can invalidate the test
        // result without SetEnabledAsync running again, so readiness must
        // re-check the current configuration, not just the IsEnabled flag.
        var context = new TestContext();
        await context.SetLocalIngestAndOpdsAsync();
        context.ConnectionTester.NextOutcome = new ConnectionTestOutcome(true, "Connected.");
        await context.Service.TestConnectionAsync(CwaConnectionTestTarget.All, CancellationToken.None);
        await context.Service.SetEnabledAsync(true, CancellationToken.None);

        await context.SetLocalIngestAndOpdsAsync(localIngestPath: "/ingest-changed");

        var error = await context.Service.GetRequestReadinessErrorAsync(CancellationToken.None);

        StringAssert.Contains(error, "Test the connection");
    }

    private sealed class TestContext
    {
        public TestContext()
        {
            Store = new FakeCwaSettingsStore();
            ConnectionTester = new FakeConnectionTester();
            Audit = new RecordingAuditWriter();

            Service = new CwaSettingsService(
                Store, new FakeCredentialProtector(), ConnectionTester, Audit, new StubCurrentUser(), new FixedClock(), SessionClient);
        }

        public FakeCwaSettingsStore Store { get; }

        public FakeConnectionTester ConnectionTester { get; }

        public RecordingAuditWriter Audit { get; }

        public CwaSettingsService Service { get; }

        public FakeSessionClient SessionClient { get; } = new();

        public Task<CwaCommandResult> SetLocalIngestOnlyAsync(string localIngestPath = "/ingest") =>
            Service.SetSettingsAsync(
                CwaTransportMode.Local, localIngestPath, null, null, null, null,
                CwaSftpAuthenticationMode.PrivateKey, null, null, null, null, CancellationToken.None);

        public Task<CwaCommandResult> SetLocalIngestAndOpdsAsync(
            string localIngestPath = "/ingest", string opdsBaseUrl = "https://cwa.example.test") =>
            Service.SetSettingsAsync(
                CwaTransportMode.Local, localIngestPath, null, null, null, null,
                CwaSftpAuthenticationMode.PrivateKey, opdsBaseUrl, null, "opds-user", null, CancellationToken.None);
    }

    private sealed class FakeCwaSettingsStore : ICwaSettingsStore
    {
        private CwaSettings? _settings;

        public Task<CwaSettings?> FindAsync(CancellationToken cancellationToken) => Task.FromResult(_settings);

        public Task<CwaSettings> GetOrCreateAsync(CancellationToken cancellationToken)
        {
            _settings ??= new CwaSettings(Now);
            return Task.FromResult(_settings);
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeConnectionTester : ICwaConnectionTester
    {
        public ConnectionTestOutcome NextOutcome { get; set; } = new(true, "Connected.");

        public Task<ConnectionTestOutcome> TestAsync(
            CwaSettings settings, CwaConnectionTestTarget target, CancellationToken cancellationToken) =>
            Task.FromResult(NextOutcome);
    }

    private sealed class FakeCredentialProtector : ICredentialProtector
    {
        public int FormatVersion => 1;

        public string Protect(string providerId, string plaintext) => plaintext;

        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }

    private sealed class FakeSessionClient : ICwaEreaderSessionClient
    {
        public bool Succeeds { get; set; } = true;
        public int Sends { get; private set; }
        public Task<CwaEreaderLoginResult> TestLoginAsync(CwaSettings settings, string serviceAccountUsername,
            string serviceAccountPassword, CancellationToken cancellationToken) =>
            Task.FromResult(new CwaEreaderLoginResult(Succeeds, Succeeds ? "Signed in." : "Sign-in failed."));

        public Task<CwaEreaderSendResult> SendSelectedAsync(CwaSettings settings, string serviceAccountUsername,
            string serviceAccountPassword, string cwaBookId, string bookFormat, bool convert, string recipientEmail,
            CancellationToken cancellationToken)
        {
            Sends++;
            throw new InvalidOperationException("A setup check must never send a book.");
        }
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public List<(string Action, string SubjectType, string? SubjectId, object? Detail)> Entries { get; } = [];

        public Task WriteAsync(
            string action, string subjectType, string? subjectId, object? detail, CancellationToken cancellationToken)
        {
            Entries.Add((action, subjectType, subjectId, detail));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public Guid? UserId => null;

        public string? DisplayName => null;
    }
}
