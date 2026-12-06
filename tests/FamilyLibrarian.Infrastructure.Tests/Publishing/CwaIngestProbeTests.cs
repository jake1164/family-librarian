using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;
using System.Reflection;
using FamilyLibrarian.Infrastructure.Publishing;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

/// <summary>
/// Approved Q12: the checks that run on their own (saving, enabling, the health pass, opening the page) and the ordinary
/// Test buttons read only; the temporary write probe runs only for the explicit write target. Fixture folders only.
/// </summary>
[TestClass]
public sealed class CwaIngestProbeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow(CwaConnectionTestTarget.Ingest)]
    [DataRow(CwaConnectionTestTarget.All)]
    public async Task TheOrdinaryIngestChecksNeverWriteToTheFolderAndLeavePermissionUnverified(CwaConnectionTestTarget target)
    {
        using var folder = new FixtureFolder();
        var tester = CreateTester();

        var outcome = await tester.TestAsync(LocalSettings(folder.Path), target, CancellationToken.None);

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.IsEmpty(Directory.GetFileSystemEntries(folder.Path), "A read-only check must not create even a temporary file.");
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.Connection);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness.LibraryAccess);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.UploadPermission);
        StringAssert.Contains(outcome.Message, "was not tested");
        StringAssert.DoesNotMatch(outcome.Message, new System.Text.RegularExpressions.Regex("writable|wrote", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public async Task AMissingFolderIsReportedAndNotCreatedByTheReadOnlyCheck()
    {
        using var folder = new FixtureFolder();
        var missing = Path.Combine(folder.Path, "not-there");

        var outcome = await CreateTester().TestAsync(LocalSettings(missing), CwaConnectionTestTarget.Ingest, CancellationToken.None);

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsFalse(Directory.Exists(missing), "Checking must not create the folder.");
        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness!.LibraryAccess);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.UploadPermission);
        StringAssert.Contains(outcome.Message, "ingest folder was not found");
    }

    [TestMethod]
    public async Task TheExplicitWriteProbeWritesAndThenRemovesItsTemporaryFile()
    {
        using var folder = new FixtureFolder();

        var outcome = await CreateTester().TestAsync(
            LocalSettings(folder.Path), CwaConnectionTestTarget.IngestWriteProbe, CancellationToken.None);

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsEmpty(Directory.GetFileSystemEntries(folder.Path), "The probe must clean up after itself.");
    }

    [TestMethod]
    public async Task AFolderThatRefusesTheWriteIsAFailedPermissionNotATransportProblem()
    {
        using var folder = new FixtureFolder();
        if (!folder.TryMakeUnwritable())
        {
            Assert.Inconclusive("This environment cannot make a folder refuse writes (for example, running as root).");
        }

        var read = await CreateTester().TestAsync(LocalSettings(folder.Path), CwaConnectionTestTarget.Ingest, CancellationToken.None);
        var write = await CreateTester().TestAsync(LocalSettings(folder.Path), CwaConnectionTestTarget.IngestWriteProbe, CancellationToken.None);

        Assert.IsTrue(read.Succeeded, "Reading the folder is allowed, and the read-only check says nothing about writing.");
        Assert.AreEqual(PublishingCheckResult.Unverified, read.Readiness!.UploadPermission);
        Assert.IsFalse(write.Succeeded);
        Assert.AreEqual(PublishingCheckResult.Failed, write.Readiness!.UploadPermission);
        StringAssert.Contains(write.Message, "does not have permission to add files");
        Assert.AreEqual(PublishingCheckResult.Passed, write.Readiness.LibraryAccess, "The folder itself was reachable.");
    }

    [TestMethod]
    public async Task AnIngestPathThatIsAFileIsNotAFolder()
    {
        using var folder = new FixtureFolder();
        var file = Path.Combine(folder.Path, "a-file");
        await File.WriteAllTextAsync(file, "x");

        var outcome = await CreateTester().TestAsync(LocalSettings(file), CwaConnectionTestTarget.Ingest, CancellationToken.None);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness!.LibraryAccess);
    }

    [TestMethod]
    public async Task AnSftpCheckThatCannotSignInDoesNotClaimAnythingAboutTheFolderOrPermission()
    {
        var settings = new CwaSettings(Now);
        settings.SetSettings(CwaTransportMode.Sftp, null, "sftp.example.test", 22, "cwa", "/ingest",
            CwaSftpAuthenticationMode.Password, null, null, null, null, null, Now);

        var outcome = await CreateTester().TestAsync(settings, CwaConnectionTestTarget.Ingest, CancellationToken.None);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness!.Connection);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.LibraryAccess);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.UploadPermission);
    }

    // ---- Cleanup after a write that worked. The write evidence and the removal outcome are reported separately. ----

    [TestMethod]
    public void ALocalProbeThatIsWrittenAndRemovedKeepsTheNormalSuccess()
    {
        using var folder = new FixtureFolder();

        var outcome = CwaConnectionTester.WriteLocalProbe(folder.Path, File.Delete);

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsNull(outcome.Readiness.UploadCleanupWarning);
        Assert.IsEmpty(Directory.GetFileSystemEntries(folder.Path));
    }

    [TestMethod]
    public void ALocalWriteFollowedByARefusedDeletionIsStillProofThatFilesCanBeAddedButNeverClaimsRemoval()
    {
        using var folder = new FixtureFolder();

        var outcome = CwaConnectionTester.WriteLocalProbe(
            folder.Path, _ => throw new UnauthorizedAccessException("Access to the path is denied."));

        var leftover = Directory.GetFiles(folder.Path).Single();
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission,
            "The folder took the file, so refusing to delete it is not a refusal to add files.");
        Assert.IsFalse(outcome.Succeeded, "Removal was not confirmed, so the probe is not a clean success.");
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, leftover);
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, "not allowed to delete");
        StringAssert.DoesNotMatch(outcome.Message, new System.Text.RegularExpressions.Regex("could not take a temporary file|does not have permission to add files"));
        StringAssert.DoesNotMatch(outcome.Message, new System.Text.RegularExpressions.Regex("then removed|was removed", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public void ALocalWriteFollowedByAnInterruptedDeletionIsUnknownCleanupNotMissingPermission()
    {
        using var folder = new FixtureFolder();

        var outcome = CwaConnectionTester.WriteLocalProbe(folder.Path, _ => throw new IOException("The network path was lost."));

        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsFalse(outcome.Succeeded);
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, "could not be confirmed");
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, Directory.GetFiles(folder.Path).Single());
        StringAssert.DoesNotMatch(outcome.Readiness.UploadCleanupWarning!, new System.Text.RegularExpressions.Regex("not allowed to delete"));
    }

    [TestMethod]
    public void ALocalDeletionThatFailsOnceAndThenWorksIsAConfirmedCleanup()
    {
        using var folder = new FixtureFolder();
        var attempts = 0;

        var outcome = CwaConnectionTester.WriteLocalProbe(folder.Path, path =>
        {
            if (attempts++ == 0)
            {
                throw new IOException("The file is in use.");
            }

            File.Delete(path);
        });

        Assert.AreEqual(2, attempts, "A failed removal is retried once.");
        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.IsNull(outcome.Readiness!.UploadCleanupWarning);
        Assert.IsEmpty(Directory.GetFileSystemEntries(folder.Path));
    }

    // File.Exists is false for a missing file but also for a lost share or an unreadable path, so cleanup never trusts it:
    // the deletion is always attempted, and File.Delete itself succeeds when the file is genuinely absent.

    [TestMethod]
    [DataRow(false, DisplayName = "I/O error")]
    [DataRow(true, DisplayName = "lost folder")]
    public void ALocalDeletionErrorIsNeverMistakenForAbsenceJustBecauseTheFileCanNoLongerBeSeen(bool lostFolder)
    {
        using var folder = new FixtureFolder();
        var calls = 0;

        // The file disappears from view (as when a share drops) and every delete reports an error.
        var outcome = CwaConnectionTester.WriteLocalProbe(folder.Path, path =>
        {
            calls++;
            File.Delete(path);
            throw lostFolder ? new DirectoryNotFoundException("Could not find a part of the path.") : new IOException("The network name is no longer available.");
        });

        Assert.AreEqual(2, calls, "Each attempt must call the deletion, not trust File.Exists.");
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsFalse(outcome.Succeeded, "Removal was never confirmed.");
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, "could not be confirmed");
        StringAssert.DoesNotMatch(outcome.Message, new System.Text.RegularExpressions.Regex("then removed|was removed"));
    }

    [TestMethod]
    public void ALocalFileThatIsGenuinelyAbsentOnTheRetryIsAConfirmedCleanup()
    {
        using var folder = new FixtureFolder();
        var calls = 0;

        // The first attempt fails after the file is already gone; the retry's delete finds nothing and, like File.Delete, succeeds.
        var outcome = CwaConnectionTester.WriteLocalProbe(folder.Path, path =>
        {
            File.Delete(path);
            if (calls++ == 0)
            {
                throw new IOException("Reported an error although the file went away.");
            }
        });

        Assert.AreEqual(2, calls);
        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.IsNull(outcome.Readiness!.UploadCleanupWarning);
    }

    [TestMethod]
    public void AnSftpProbeThatIsWrittenAndRemovedKeepsTheNormalSuccess()
    {
        var sftp = new FakeSftp.Script();

        var outcome = CwaConnectionTester.WriteSftpProbe(FakeSftp.Create(sftp), "/ingest");

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsNull(outcome.Readiness.UploadCleanupWarning);
        Assert.AreEqual(1, sftp.Deletes);
    }

    [TestMethod]
    public void AnSftpUploadFollowedByARefusedDeletionIsStillProofThatFilesCanBeAddedButNeverClaimsRemoval()
    {
        var sftp = new FakeSftp.Script { DeleteFails = _ => new SftpPermissionDeniedException("Permission denied"), ExistsAfterUpload = true };

        var outcome = CwaConnectionTester.WriteSftpProbe(FakeSftp.Create(sftp), "/ingest");

        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission,
            "The server took the upload, so refusing to delete it is not a refusal to add files.");
        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(2, sftp.Deletes, "The cleanup is retried.");
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, sftp.UploadedPath!);
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, "not allowed to delete");
        StringAssert.DoesNotMatch(outcome.Message, new System.Text.RegularExpressions.Regex("then removed|was removed|does not have permission to add files", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [TestMethod]
    public void AnSftpUploadFollowedByALostConnectionLeavesCleanupUnknownWithTheLeftoverPath()
    {
        var sftp = new FakeSftp.Script
        {
            DeleteFails = _ => new SshConnectionException("Connection reset by peer"),
            ExistsFailsAfterDelete = new SshConnectionException("Connection reset by peer")
        };

        var outcome = CwaConnectionTester.WriteSftpProbe(FakeSftp.Create(sftp), "/ingest");

        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsFalse(outcome.Succeeded);
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, "could not be confirmed");
        StringAssert.Contains(outcome.Readiness.UploadCleanupWarning, sftp.UploadedPath!);
        StringAssert.DoesNotMatch(outcome.Readiness.UploadCleanupWarning!, new System.Text.RegularExpressions.Regex("not allowed to delete"));
    }

    [TestMethod]
    public void AnSftpDeletionThatFailsOnceAndThenWorksIsAConfirmedCleanup()
    {
        var sftp = new FakeSftp.Script { DeleteFails = attempt => attempt == 1 ? new SshConnectionException("blip") : null };

        var outcome = CwaConnectionTester.WriteSftpProbe(FakeSftp.Create(sftp), "/ingest");

        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        Assert.IsNull(outcome.Readiness!.UploadCleanupWarning);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness.UploadPermission);
    }

    [TestMethod]
    public void AnSftpRefusedUploadIsFailedPermissionAndALostConnectionIsUnverified()
    {
        var refused = CwaConnectionTester.WriteSftpProbe(
            FakeSftp.Create(new FakeSftp.Script { UploadFails = new SftpPermissionDeniedException("Permission denied") }), "/ingest");
        var dropped = CwaConnectionTester.WriteSftpProbe(
            FakeSftp.Create(new FakeSftp.Script { UploadFails = new SshConnectionException("Connection reset") }), "/ingest");

        Assert.AreEqual(PublishingCheckResult.Failed, refused.Readiness!.UploadPermission);
        Assert.AreEqual(PublishingCheckResult.Unverified, dropped.Readiness!.UploadPermission);
        Assert.IsNull(refused.Readiness.UploadCleanupWarning);
        Assert.IsNull(dropped.Readiness.UploadCleanupWarning);
    }

    /// <summary>A scripted <see cref="ISftpClient"/> that supports only the three calls the write probe makes.</summary>
    public class FakeSftp : DispatchProxy
    {
        public sealed class Script
        {
            public Exception? UploadFails { get; init; }
            public bool ExistsAfterUpload { get; init; } = true;
            public Func<int, Exception?>? DeleteFails { get; init; }
            public Exception? ExistsFailsAfterDelete { get; init; }
            public int Deletes { get; set; }
            public string? UploadedPath { get; set; }
            public bool Removed { get; set; }
        }

        private Script _script = new();

        public static ISftpClient Create(Script script)
        {
            var proxy = Create<ISftpClient, FakeSftp>();
            ((FakeSftp)(object)proxy)._script = script;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case "UploadFile":
                    if (_script.UploadFails is { } uploadFailure)
                    {
                        throw uploadFailure;
                    }

                    _script.UploadedPath = (string)args![1]!;
                    return null;
                case "Exists":
                    if (_script.Deletes > 0 && _script.ExistsFailsAfterDelete is { } existsFailure)
                    {
                        throw existsFailure;
                    }

                    return _script.UploadedPath is not null && _script.ExistsAfterUpload && !_script.Removed;
                case "DeleteFile":
                    _script.Deletes++;
                    if (_script.DeleteFails?.Invoke(_script.Deletes) is { } deleteFailure)
                    {
                        throw deleteFailure;
                    }

                    _script.Removed = true;
                    return null;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }

    private static CwaConnectionTester CreateTester() => new(new TestCredentialProtector(), new StubHttpClientFactory());

    private static CwaSettings LocalSettings(string path)
    {
        var settings = new CwaSettings(Now);
        settings.SetSettings(CwaTransportMode.Local, path, null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, null, null, null, null, null, Now);
        return settings;
    }

    private sealed class TestCredentialProtector : ICredentialProtector
    {
        public int FormatVersion => 1;

        public string Protect(string providerId, string plaintext) => plaintext;

        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class FixtureFolder : IDisposable
    {
        private UnixFileMode? _originalMode;

        public FixtureFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fl-cwa-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        /// <summary>Makes the folder refuse new files; true only when a plain write really is refused afterwards.</summary>
        public bool TryMakeUnwritable()
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var info = new DirectoryInfo(Path);
                    var security = info.GetAccessControl();
                    security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                        System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                        System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.AppendData,
                        System.Security.AccessControl.InheritanceFlags.None,
                        System.Security.AccessControl.PropagationFlags.None,
                        System.Security.AccessControl.AccessControlType.Deny));
                    info.SetAccessControl(security);
                }
                else
                {
                    _originalMode = File.GetUnixFileMode(Path);
                    File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                }

                var canary = System.IO.Path.Combine(Path, "canary");
                try
                {
                    File.WriteAllText(canary, "x");
                    File.Delete(canary);
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var info = new DirectoryInfo(Path);
                    var security = info.GetAccessControl();
                    foreach (System.Security.AccessControl.FileSystemAccessRule rule in
                        security.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)))
                    {
                        if (rule.AccessControlType == System.Security.AccessControl.AccessControlType.Deny)
                        {
                            security.RemoveAccessRule(rule);
                        }
                    }

                    info.SetAccessControl(security);
                }
                else if (_originalMode is { } mode)
                {
                    File.SetUnixFileMode(Path, mode);
                }

                Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A fixture folder left in the temp directory is not worth failing a test over.
            }
        }
    }
}
