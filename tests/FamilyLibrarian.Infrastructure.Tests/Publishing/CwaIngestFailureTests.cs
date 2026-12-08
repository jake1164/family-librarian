using System.Net.Sockets;
using FamilyLibrarian.Application.Publishing;
using Renci.SshNet.Common;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

/// <summary>
/// A permission refusal and a transport failure need different fixes and only the first says anything about permission.
/// These construct the real SSH library's exception types, because the classifier (which may not reference that library)
/// recognises them by name.
/// </summary>
[TestClass]
public sealed class CwaIngestFailureTests
{
    [TestMethod]
    public void RefusalsAreEvidenceOfAMissingPermission()
    {
        foreach (Exception refusal in new Exception[]
        {
            new SftpPermissionDeniedException("Permission denied"),
            new UnauthorizedAccessException("Access to the path is denied."),
            new IOException("Read-only file system : '/ingest/x.tmp'")
        })
        {
            var failure = CwaIngestFailure.Describe(refusal, CwaIngestStep.Write);

            Assert.AreEqual(CwaIngestFailureKind.PermissionRefused, failure.Kind, refusal.GetType().Name);
            Assert.IsTrue(failure.IsPermissionRefusal);
            StringAssert.Contains(failure.Message, "does not have permission to add files");
        }
    }

    [TestMethod]
    public void TransportFailuresAreNeverReportedAsAPermissionProblem()
    {
        foreach (Exception transport in new Exception[]
        {
            new SocketException((int)SocketError.ConnectionRefused),
            new SshConnectionException("Connection reset"),
            new SshOperationTimeoutException("Timed out"),
            new TimeoutException("Timed out"),
            new IOException("Broken pipe")
        })
        {
            var failure = CwaIngestFailure.Describe(transport, CwaIngestStep.Write);

            Assert.IsFalse(failure.IsPermissionRefusal, transport.GetType().Name);
            Assert.IsFalse(
                failure.Message.Contains("does not have permission", StringComparison.OrdinalIgnoreCase),
                failure.Message);
        }

        StringAssert.Contains(
            CwaIngestFailure.Describe(new SshConnectionException("down"), CwaIngestStep.Connect).Message,
            "says nothing about permissions");
        Assert.AreEqual(CwaIngestFailureKind.TimedOut, CwaIngestFailure.Describe(new TimeoutException(), CwaIngestStep.Write).Kind);
        Assert.AreEqual(CwaIngestFailureKind.Unreachable,
            CwaIngestFailure.Describe(new SocketException((int)SocketError.HostUnreachable), CwaIngestStep.Connect).Kind);
    }

    [TestMethod]
    public void SignInRejectionAndAMissingFolderAreEachNamedForWhatTheyAre()
    {
        var signIn = CwaIngestFailure.Describe(new SshAuthenticationException("Permission denied (password)."), CwaIngestStep.Connect);
        Assert.AreEqual(CwaIngestFailureKind.NotAuthenticated, signIn.Kind);
        Assert.IsFalse(signIn.IsPermissionRefusal);
        StringAssert.Contains(signIn.Message, "rejected the sign-in");

        Assert.AreEqual(CwaIngestFailureKind.PathNotFound,
            CwaIngestFailure.Describe(new SftpPathNotFoundException("No such file"), CwaIngestStep.OpenFolder).Kind);
        Assert.AreEqual(CwaIngestFailureKind.PathNotFound,
            CwaIngestFailure.Describe(new DirectoryNotFoundException(), CwaIngestStep.OpenFolder).Kind);
        Assert.AreEqual(CwaIngestFailureKind.StorageFull,
            CwaIngestFailure.Describe(new IOException("No space left on device"), CwaIngestStep.Write).Kind);
    }

    [TestMethod]
    public void AWrappedCauseIsStillClassified()
    {
        var wrapped = new InvalidOperationException("Upload failed.", new SftpPermissionDeniedException("denied"));

        Assert.AreEqual(CwaIngestFailureKind.PermissionRefused, CwaIngestFailure.Describe(wrapped, CwaIngestStep.Write).Kind);
        Assert.AreEqual(CwaIngestFailureKind.Other,
            CwaIngestFailure.Describe(new InvalidOperationException("odd"), CwaIngestStep.Write).Kind);
    }

    [TestMethod]
    public void TechnicalDetailIsSanitizedAndBounded()
    {
        var hostile = new IOException(
            "failed for sftp://admin:hunter2secret@host/ingest password=SuperSecret123 token: abcdefgh12345678\r\n" +
            new string('x', 2_000));

        var message = CwaIngestFailure.Describe(hostile, CwaIngestStep.Write).Message;

        Assert.IsFalse(message.Contains("hunter2secret", StringComparison.Ordinal), message);
        Assert.IsFalse(message.Contains("SuperSecret123", StringComparison.Ordinal), message);
        Assert.IsFalse(message.Contains("abcdefgh12345678", StringComparison.Ordinal), message);
        Assert.IsFalse(message.Contains('\n'));
        Assert.IsLessThan(900, message.Length);
        StringAssert.Contains(message, "Technical detail:");
    }
}
