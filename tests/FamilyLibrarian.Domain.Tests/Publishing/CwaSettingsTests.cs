using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Domain.Tests.Publishing;

[TestClass]
public sealed class CwaSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 17, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void NewSettingsDefaultToPrivateKeyAuthentication()
    {
        var settings = new CwaSettings(Now);

        Assert.AreEqual(CwaSftpAuthenticationMode.PrivateKey, settings.SftpAuthenticationMode);
    }

    [TestMethod]
    public void ChangingTheSftpEndpointClearsTrustedHostKey()
    {
        var settings = new CwaSettings(Now);
        settings.SetSettings(
            CwaTransportMode.Sftp,
            null,
            "sftp.example.test",
            22,
            "cwa",
            "/ingest",
            CwaSftpAuthenticationMode.Password,
            null,
            null,
            null,
            null,
            null,
            Now);
        settings.TrustSftpHostKey("SHA256:initial-fingerprint", null, Now);

        settings.SetSettings(
            CwaTransportMode.Sftp,
            null,
            "replacement.example.test",
            22,
            "cwa",
            "/ingest",
            CwaSftpAuthenticationMode.Password,
            null,
            null,
            null,
            null,
            null,
            Now.AddMinutes(1));

        Assert.IsNull(settings.SftpHostKeyFingerprint);
        Assert.IsNull(settings.SftpHostKeyTrustedAtUtc);
    }

    [TestMethod]
    public void ChangingAuthenticationDoesNotClearTrustedHostKey()
    {
        var settings = new CwaSettings(Now);
        settings.SetSettings(
            CwaTransportMode.Sftp,
            null,
            "sftp.example.test",
            22,
            "cwa",
            "/ingest",
            CwaSftpAuthenticationMode.PrivateKey,
            null,
            null,
            null,
            null,
            null,
            Now);
        settings.TrustSftpHostKey("SHA256:initial-fingerprint", null, Now);

        settings.SetSettings(
            CwaTransportMode.Sftp,
            null,
            "sftp.example.test",
            22,
            "cwa",
            "/ingest",
            CwaSftpAuthenticationMode.Password,
            null,
            null,
            null,
            null,
            null,
            Now.AddMinutes(1));

        Assert.AreEqual("SHA256:initial-fingerprint", settings.SftpHostKeyFingerprint);
    }

    [TestMethod]
    public void ChangingTheIngestSettingsForgetsTheReadinessResultsIncludingTheWriteProbe()
    {
        var settings = new CwaSettings(Now);
        settings.SetSettings(CwaTransportMode.Local, "/ingest", null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, null, null, null, null, null, Now);
        settings.RecordCapabilityTest(CwaCapability.Ingest, true, "ok", null, Now,
            PublishingCheckResult.Passed, PublishingCheckResult.Passed);
        settings.RecordIngestWriteProbe(PublishingCheckResult.Passed, "wrote", null, Now);

        // The write probe is recorded apart from the ingest check and leaves it alone.
        Assert.AreEqual(PublishingCheckResult.Passed, settings.IngestFolderAccessResult);
        Assert.AreEqual(PublishingCheckResult.Passed, settings.IngestWriteResult);
        Assert.AreEqual(true, settings.IngestLastTestSucceeded);

        settings.SetSettings(CwaTransportMode.Local, "/elsewhere", null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, null, null, null, null, null, Now);

        Assert.IsNull(settings.IngestConnectionResult);
        Assert.IsNull(settings.IngestFolderAccessResult);
        Assert.IsNull(settings.IngestWriteResult);
        Assert.IsNull(settings.IngestWriteTestedAtUtc);
        Assert.IsNull(settings.IngestWriteMessage);
    }

    [TestMethod]
    public void ChangingOnlyTheCatalogLeavesTheIngestWriteProbeResultAlone()
    {
        var settings = new CwaSettings(Now);
        settings.SetSettings(CwaTransportMode.Local, "/ingest", null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, "https://cwa.example.test", null, null, null, null, Now);
        settings.RecordIngestWriteProbe(PublishingCheckResult.Failed, "refused", null, Now);

        settings.SetSettings(CwaTransportMode.Local, "/ingest", null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, "https://other.example.test", null, null, null, null, Now);

        Assert.AreEqual(PublishingCheckResult.Failed, settings.IngestWriteResult);
    }
}
