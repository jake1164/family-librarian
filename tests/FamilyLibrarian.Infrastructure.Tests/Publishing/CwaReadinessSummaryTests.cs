using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

/// <summary>
/// Approved Q12 for CWA: connection/sign-in, folder access, permission evidence and the latest real publish are separate
/// results, and a passing sign-in or catalog read never stands in for publishing.
/// </summary>
[TestClass]
public sealed class CwaReadinessSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AGreenSignInAndCatalogReadLeaveWritePermissionUnverifiedAndPublishingNotChecked()
    {
        var status = Status(
            connection: PublishingCheckResult.Passed,
            folder: PublishingCheckResult.Passed,
            opds: true);

        var checks = CwaReadinessSummary.Build(status);

        Assert.AreEqual("Passed", Find(checks, "Ingest connection and sign-in").Result);
        Assert.AreEqual("Passed", Find(checks, "Ingest folder access").Result);
        Assert.AreEqual("Unverified", Find(checks, "Write permission").Result);
        Assert.AreEqual("Passed", Find(checks, "Catalog (OPDS) read").Result);
        Assert.AreEqual("NotChecked", Find(checks, "Publishing").Result);
        StringAssert.Contains(Find(checks, "Catalog (OPDS) read").Detail, "does not show that publishing works");
        StringAssert.Contains(Find(checks, "Ingest folder access").Detail, "does not show that files may be added");
        StringAssert.Contains(Find(checks, "Write permission").Detail, "Test write access");
        Assert.AreEqual(1, checks.Count(check => check.Result == "Unverified"));
    }

    [TestMethod]
    public void NothingIsClaimedBeforeAnyCheckHasRun()
    {
        var checks = CwaReadinessSummary.Build(Status());

        Assert.IsTrue(checks.All(check => check.Result == "NotChecked"), string.Join(", ", checks.Select(c => $"{c.Capability}={c.Result}")));
    }

    [TestMethod]
    public void AnExplicitWriteProbeIsShownWithItsOwnResultAndTime()
    {
        var passed = Find(CwaReadinessSummary.Build(Status(
            connection: PublishingCheckResult.Passed, folder: PublishingCheckResult.Passed,
            write: PublishingCheckResult.Passed, writeAt: Now)), "Write permission");
        var refused = Find(CwaReadinessSummary.Build(Status(
            connection: PublishingCheckResult.Passed, folder: PublishingCheckResult.Passed,
            write: PublishingCheckResult.Failed, writeMessage: "The ingest folder refused the write.")), "Write permission");

        Assert.AreEqual("Passed", passed.Result);
        StringAssert.Contains(passed.Detail, "2026-12-05 12:00 UTC");
        Assert.AreEqual("Failed", refused.Result);
        StringAssert.Contains(refused.Detail, "refused the write");
    }

    [TestMethod]
    public void APassedWriteWithAnUnconfirmedCleanupSaysSoAndNeverClaimsRemoval()
    {
        const string warning = "The temporary probe file may still be there: /ingest/.family-librarian-probe-1.tmp.";
        var clean = Find(CwaReadinessSummary.Build(Status(
            connection: PublishingCheckResult.Passed, folder: PublishingCheckResult.Passed,
            write: PublishingCheckResult.Passed, writeAt: Now)), "Write permission");
        var unconfirmed = Find(CwaReadinessSummary.Build(Status(
            connection: PublishingCheckResult.Passed, folder: PublishingCheckResult.Passed,
            write: PublishingCheckResult.Passed, writeAt: Now, writeMessage: warning)), "Write permission");

        StringAssert.Contains(clean.Detail, "then removed");
        Assert.AreEqual("Passed", unconfirmed.Result, "The folder did accept the file.");
        StringAssert.Contains(unconfirmed.Detail, warning);
        StringAssert.Contains(unconfirmed.Detail, "not confirmed");
        StringAssert.DoesNotMatch(unconfirmed.Detail, new System.Text.RegularExpressions.Regex("then removed|was removed"));
    }

    [TestMethod]
    public void OnlyARealPublishSpeaksForThePublishingStep()
    {
        static string ResultFor(LibraryImportStatus status) => Find(
            CwaReadinessSummary.Build(Status(latest: new CwaPublishOutcome(status, Now))), "Publishing").Result;

        Assert.AreEqual("Passed", ResultFor(LibraryImportStatus.Available));
        Assert.AreEqual("Failed", ResultFor(LibraryImportStatus.Failed));
        Assert.AreEqual("Unverified", ResultFor(LibraryImportStatus.AwaitingVerification));
    }

    [TestMethod]
    public void AFailedCheckShowsItsSavedMessageSoTheFailureIsActionable()
    {
        var status = Status(
            connection: PublishingCheckResult.Failed,
            folder: PublishingCheckResult.Unverified,
            ingest: new CwaCapabilityHealth(Now, false, "The destination rejected the sign-in. Check the SFTP username."));

        var checks = CwaReadinessSummary.Build(status);

        StringAssert.Contains(Find(checks, "Ingest connection and sign-in").Detail, "rejected the sign-in");
        Assert.AreEqual("Unverified", Find(checks, "Ingest folder access").Result);
    }

    [TestMethod]
    public void TheFormTestShowsThreeIngestResultsAndNoPublishingOrCatalogClaim()
    {
        var checks = CwaReadinessSummary.BuildForIngestTest(
            CwaTransportMode.Local,
            new PublishingReadiness(PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Unverified));

        Assert.HasCount(3, checks);
        Assert.AreEqual("Unverified", Find(checks, "Write permission").Result);
        Assert.IsFalse(checks.Any(check => check.Capability == "Publishing" || check.Capability.Contains("OPDS", StringComparison.Ordinal)));
    }

    private static PublishingReadinessCheck Find(IReadOnlyList<PublishingReadinessCheck> checks, string capability) =>
        checks.Single(check => check.Capability == capability);

    private static CwaStatus Status(
        PublishingCheckResult? connection = null,
        PublishingCheckResult? folder = null,
        PublishingCheckResult? write = null,
        DateTimeOffset? writeAt = null,
        string? writeMessage = null,
        bool? opds = null,
        CwaCapabilityHealth? ingest = null,
        CwaPublishOutcome? latest = null) => new(
            true, CwaTransportMode.Sftp, null, "sftp.example.test", 22, "cwa", "/ingest", CwaSftpAuthenticationMode.Password,
            false, null, null, false, null, null, true, null, null, "SHA256:fixture", Now,
            "https://cwa.example.test", null, null, false, null, null, null, false, null, null, null, null, null,
            IngestHealth: ingest,
            OpdsHealth: opds is null ? null : new CwaCapabilityHealth(Now, opds, opds == true ? "Catalog ok." : "Catalog failed."),
            IngestConnectionResult: connection,
            IngestFolderAccessResult: folder,
            IngestWriteResult: write,
            IngestWriteTestedAtUtc: writeAt,
            IngestWriteMessage: writeMessage,
            LatestPublishOutcome: latest);
}
