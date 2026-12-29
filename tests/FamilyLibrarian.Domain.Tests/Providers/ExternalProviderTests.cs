using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Domain.Tests.Providers;

[TestClass]
public sealed class ExternalProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void TheProvidersManifestVersionIsRecordedOnlyWhenTheManifestWasReached()
    {
        var provider = new ExternalProvider("example-source", "Example", "https://example.test", Now);

        provider.RecordTestResult(
            true, "x", "2", "operations:search", null, Now, manifestReached: true, providerVersion: "1.4.2");
        Assert.AreEqual("1.4.2", provider.CachedProviderVersion);

        provider.RecordTestResult(false, "unreachable", "2", "operations:search", null, Now, providerVersion: "9.9.9");
        Assert.AreEqual("1.4.2", provider.CachedProviderVersion);
    }

    [TestMethod]
    public void HealthIssuesAreReplacedByEveryProbeSoAStaleReasonNeverLingers()
    {
        var provider = new ExternalProvider("example-source", "Example", "https://example.test", Now);
        var issues = new[] { new ProviderHealthIssue("search", "no-indexers", "No indexer.") };

        provider.RecordTestResult(
            false, "x", "2", "operations:search", null, Now, healthStatus: "Degraded",
            searchOperationStatus: "Degraded", acquireOperationStatus: "Available",
            manifestReached: true, healthIssues: issues);
        CollectionAssert.AreEqual(issues, provider.CachedHealthIssues.ToArray());

        provider.RecordHealthCheck(true, "x", "Healthy", "Available", "Available", Now);
        Assert.AreEqual(0, provider.CachedHealthIssues.Count);

        provider.RecordHealthCheck(false, "x", "Degraded", "Degraded", "Available", Now, issues);
        CollectionAssert.AreEqual(issues, provider.CachedHealthIssues.ToArray());

        provider.RecordTestResult(
            true, "x", "2", "operations:search", null, Now, healthStatus: "Healthy",
            searchOperationStatus: "Available", acquireOperationStatus: "Available", manifestReached: true);
        Assert.AreEqual(0, provider.CachedHealthIssues.Count);
    }

    [TestMethod]
    public void ADegradedHealthResultStillUpdatesTheCachedHealthSearchAndAcquireStatus()
    {
        var provider = new ExternalProvider("libgen", "LibGen", "https://libgen.example", Now);
        provider.RecordTestResult(
            succeeded: true,
            message: "Reached LibGen (protocol v2).",
            protocolVersion: "2",
            capabilities: "operations:search,acquire",
            actorUserId: null,
            testedAtUtc: Now,
            instanceId: "instance-1",
            healthStatus: "Healthy",
            searchOperationStatus: "Available",
            acquireOperationStatus: "Available",
            manifestReached: true);

        // A later test reaches the manifest and /health again, but this time
        // /health itself reports degraded (search unavailable) -- not fully
        // operational, yet still a fresh, real observation of the provider's
        // reported health/search/acquire state.
        provider.RecordTestResult(
            succeeded: false,
            message: "The manifest was reachable, but LibGen reported its search or acquire capability as unavailable.",
            protocolVersion: "2",
            capabilities: "operations:search,acquire",
            actorUserId: null,
            testedAtUtc: Now.AddMinutes(5),
            instanceId: "instance-1",
            healthStatus: "Degraded",
            searchOperationStatus: "Unavailable",
            acquireOperationStatus: "Available",
            manifestReached: true);

        Assert.AreEqual(false, provider.LastTestSucceeded);
        Assert.AreEqual("Degraded", provider.CachedHealthStatus);
        Assert.AreEqual("Unavailable", provider.CachedSearchOperationStatus);
        Assert.AreEqual("Available", provider.CachedAcquireOperationStatus);
    }

    [TestMethod]
    public void AnUnreachableProviderPreservesThePreviouslyCachedHealthStatus()
    {
        var provider = new ExternalProvider("libgen", "LibGen", "https://libgen.example", Now);
        provider.RecordTestResult(
            succeeded: true,
            message: "Reached LibGen (protocol v2).",
            protocolVersion: "2",
            capabilities: "operations:search,acquire",
            actorUserId: null,
            testedAtUtc: Now,
            instanceId: "instance-1",
            healthStatus: "Healthy",
            searchOperationStatus: "Available",
            acquireOperationStatus: "Available",
            manifestReached: true);

        // No manifest/health response at all this time -- the cached values
        // from the last real probe must survive untouched.
        provider.RecordTestResult(
            succeeded: false,
            message: "The provider is unreachable: timed out.",
            protocolVersion: provider.CachedProtocolVersion,
            capabilities: provider.CachedCapabilities,
            actorUserId: null,
            testedAtUtc: Now.AddMinutes(5));

        Assert.AreEqual(false, provider.LastTestSucceeded);
        Assert.AreEqual("Healthy", provider.CachedHealthStatus);
        Assert.AreEqual("Available", provider.CachedSearchOperationStatus);
        Assert.AreEqual("Available", provider.CachedAcquireOperationStatus);
    }

    [TestMethod]
    public void ANewProviderStartsWithTheDefaultAutomaticAttemptLimit()
    {
        var provider = new ExternalProvider("example-source", "Example Source", "https://source.invalid", Now);

        Assert.AreEqual(ExternalProvider.DefaultAutomaticAttemptLimit, provider.AutomaticAttemptLimit);
        Assert.AreEqual(3, provider.AutomaticAttemptLimit);
    }

    [TestMethod]
    public void AMeteredSourceCanBeLimitedToASingleAutomaticAttempt()
    {
        // The setting an administrator uses for a source with a limited
        // download allowance: spend one download, then ask a person.
        var provider = new ExternalProvider("example-source", "Example Source", "https://source.invalid", Now);

        provider.SetAutomaticAttemptLimit(1, actorUserId: null, Now);

        Assert.AreEqual(1, provider.AutomaticAttemptLimit);
    }

    [TestMethod]
    public void AnAutomaticAttemptLimitOutsideTheAllowedRangeIsRejected()
    {
        var provider = new ExternalProvider("example-source", "Example Source", "https://source.invalid", Now);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => provider.SetAutomaticAttemptLimit(0, actorUserId: null, Now));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => provider.SetAutomaticAttemptLimit(
                ExternalProvider.MaximumAutomaticAttemptLimit + 1, actorUserId: null, Now));
    }

    [TestMethod]
    public void AnArchivedSourceIsOffHasNoKeyAndCannotBeSwitchedOn()
    {
        var provider = new ExternalProvider("example-source", "Example Source", "https://source.invalid", Now);
        provider.SetApiKey("protected", 1, "1234", actorUserId: null, Now);
        provider.SetFallbackSearch(true, 60, actorUserId: null, Now);
        provider.SetEnabled(true, actorUserId: null, Now);

        provider.Archive(actorUserId: null, Now.AddDays(1));

        Assert.AreEqual(Now.AddDays(1), provider.ArchivedAtUtc);
        Assert.IsFalse(provider.IsEnabled);
        Assert.IsFalse(provider.HasApiKey);
        Assert.IsNull(provider.ApiKeyHint);
        Assert.IsFalse(provider.FallbackSearchEnabled);
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.SetEnabled(true, actorUserId: null, Now));
    }

    [TestMethod]
    public void ASourceRegisteredAgainKeepsItsIdentityAndNoneOfItsOldSettings()
    {
        var provider = new ExternalProvider("example-source", "Example Source", "https://source.invalid", Now);
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.Restore("Other", "https://other.invalid", null, Now));
        var id = provider.Id;
        provider.SetAutomaticAttemptLimit(1, actorUserId: null, Now);
        provider.SetConfidenceLevels(ProviderConfidenceLevel.Liberal, ProviderConfidenceLevel.Liberal, null, null, Now);
        provider.SetRecheckSchedule(ProviderRecheckSchedule.Manual, actorUserId: null, Now);
        provider.RecordTestResult(
            true, "ok", "2", "features:fallback-search", null, Now, "instance-a", managementUrl: "https://old.invalid", manifestReached: true);
        provider.Archive(actorUserId: null, Now);

        provider.Restore("Other", "https://other.invalid", actorUserId: null, Now.AddDays(1));

        Assert.AreEqual((id, "example-source", "Other", "https://other.invalid"),
            (provider.Id, provider.ProviderId, provider.DisplayName, provider.BaseUrl));
        Assert.IsFalse(provider.IsArchived);
        Assert.IsFalse(provider.IsEnabled);
        Assert.AreEqual(ExternalProvider.DefaultAutomaticAttemptLimit, provider.AutomaticAttemptLimit);
        Assert.AreEqual(ProviderConfidenceLevel.Strict, provider.ConfidenceLevel);
        Assert.IsNull(provider.EbookConfidenceLevel);
        Assert.AreEqual(ExternalProvider.DefaultRecheckSchedule, provider.RecheckSchedule);
        Assert.IsNull(provider.CachedCapabilities);
        Assert.IsNull(provider.CachedInstanceId);
        Assert.IsNull(provider.CachedManagementUrl);
    }
}
