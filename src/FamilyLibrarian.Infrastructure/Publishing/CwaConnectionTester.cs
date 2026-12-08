using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;
using Renci.SshNet;

namespace FamilyLibrarian.Infrastructure.Publishing;

/// <summary>
/// Checks CWA reachability. The ingest check is read-only: it reaches the transport, signs in and opens the configured
/// folder, and says nothing about permission to add files (that readiness result stays Unverified). Writing to the folder
/// happens only for <see cref="CwaConnectionTestTarget.IngestWriteProbe"/>, which an administrator must request.
/// </summary>
public sealed class CwaConnectionTester(ICredentialProtector protector, IHttpClientFactory httpClientFactory)
    : ICwaConnectionTester
{
    private const string WriteNotTested =
        "Not tested. A read-only check cannot show whether Family Librarian may add files to the folder. " +
        "Use Test write access to find out; it writes a temporary file and removes it.";

    public async Task<ConnectionTestOutcome> TestAsync(
        CwaSettings settings,
        CwaConnectionTestTarget target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (target == CwaConnectionTestTarget.Opds)
        {
            return await TestOpdsAsync(settings, cancellationToken);
        }

        var writeProbe = target == CwaConnectionTestTarget.IngestWriteProbe;
        var transportOutcome = settings.TransportMode == CwaTransportMode.Local
            ? TestLocal(settings, writeProbe)
            : await TestSftpAsync(settings, writeProbe, cancellationToken);

        if (target != CwaConnectionTestTarget.All || !transportOutcome.Succeeded)
        {
            return transportOutcome;
        }

        var opdsOutcome = await TestOpdsAsync(settings, cancellationToken);
        return opdsOutcome.Succeeded
            ? transportOutcome with { Message = $"{transportOutcome.Message} {opdsOutcome.Message}" }
            : opdsOutcome;
    }

    private static ConnectionTestOutcome Outcome(
        bool succeeded,
        string message,
        PublishingCheckResult connection,
        PublishingCheckResult folder,
        PublishingCheckResult write,
        string? connectionDetail = null,
        string? folderDetail = null,
        string? writeDetail = null,
        string? cleanupWarning = null) =>
        new(succeeded, message, Readiness: new PublishingReadiness(
            connection, folder, write, connectionDetail, folderDetail, writeDetail, cleanupWarning));

    /// <summary>A failed write probe is evidence about permission only when the destination refused; anything else is unknown.</summary>
    private static PublishingCheckResult WriteResultFor(CwaIngestFailure failure) =>
        failure.IsPermissionRefusal ? PublishingCheckResult.Failed : PublishingCheckResult.Unverified;

    private static ConnectionTestOutcome TestLocal(CwaSettings settings, bool writeProbe)
    {
        const string noSignIn = "A local folder needs no network connection or sign-in; reaching it is checked as folder access.";
        if (string.IsNullOrWhiteSpace(settings.LocalIngestPath))
        {
            return Outcome(
                false, "No local ingest path is configured.",
                PublishingCheckResult.Failed, PublishingCheckResult.Failed, PublishingCheckResult.Unverified,
                "No local ingest path is configured.", "No local ingest path is configured.");
        }

        var path = settings.LocalIngestPath;
        if (writeProbe)
        {
            return WriteLocalProbe(path, File.Delete);
        }

        try
        {
            if (!Directory.Exists(path))
            {
                var missing = CwaIngestFailure.Describe(CwaIngestFailureKind.PathNotFound, CwaIngestStep.OpenFolder);
                return Outcome(
                    false, $"The local ingest path could not be opened. {missing.Message}",
                    PublishingCheckResult.Failed, PublishingCheckResult.Failed, PublishingCheckResult.Unverified,
                    noSignIn, missing.Message, WriteNotTested);
            }

            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            entries.MoveNext();
            return Outcome(
                true,
                "The local ingest folder was found and can be read. Whether files can be added was not tested.",
                PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Unverified,
                noSignIn, "The configured folder was found and its contents can be listed.", WriteNotTested);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var failure = CwaIngestFailure.Describe(exception, CwaIngestStep.OpenFolder);
            return Outcome(
                false, $"The local ingest path could not be opened. {failure.Message}",
                PublishingCheckResult.Failed, PublishingCheckResult.Failed, PublishingCheckResult.Unverified,
                noSignIn, failure.Message, WriteNotTested);
        }
    }

    /// <summary>
    /// Writes a temporary file into the folder and removes it. A write that worked is evidence that files can be added, and
    /// that stands even when the removal afterwards fails: the removal outcome is reported on its own as a cleanup warning,
    /// and removal is claimed only when it was confirmed.
    /// </summary>
    internal static ConnectionTestOutcome WriteLocalProbe(string path, Action<string> deleteFile)
    {
        const string noSignIn = "A local folder needs no network connection or sign-in; reaching it is checked as folder access.";
        var probePath = Path.Combine(path, $".family-librarian-probe-{Guid.NewGuid():N}.tmp");
        var probeMayExist = false;
        try
        {
            Directory.CreateDirectory(path);
            probeMayExist = true;
            File.WriteAllText(probePath, "probe");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var failure = CwaIngestFailure.Describe(exception, CwaIngestStep.Write);
            var cleanup = probeMayExist ? RemoveLocalProbe(probePath, deleteFile) : null;
            var message = $"The local ingest folder could not take a temporary file. {failure.Message}{Appended(cleanup)}";
            return Outcome(
                false, message,
                PublishingCheckResult.Passed, failure.Kind == CwaIngestFailureKind.PathNotFound
                    ? PublishingCheckResult.Failed : PublishingCheckResult.Passed,
                WriteResultFor(failure),
                noSignIn, null, message, cleanup);
        }

        var warning = RemoveLocalProbe(probePath, deleteFile);
        if (warning is null)
        {
            return Outcome(
                true,
                "The local ingest folder accepted a temporary file, which was then removed.",
                PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Passed,
                noSignIn, "The configured folder was found.",
                "A temporary file was written and removed.");
        }

        var unconfirmed = $"{FileAcceptedButNotRemoved} {warning}";
        return Outcome(
            false, unconfirmed,
            PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Passed,
            noSignIn, "The configured folder was found.", unconfirmed, warning);
    }

    /// <summary>
    /// Removes the probe, trying twice. Null when it is gone; otherwise a warning saying where it may remain. The deletion is
    /// always attempted and never guarded by File.Exists, which also returns false on a permission or I/O error (a lost share,
    /// an unreadable path) and would turn those into a claimed removal; File.Delete itself succeeds when the file is absent.
    /// </summary>
    private static string? RemoveLocalProbe(string probePath, Action<string> deleteFile)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                deleteFile(probePath);
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                last = exception;
            }
        }

        return CleanupWarning(probePath, last!);
    }

    private const string FileAcceptedButNotRemoved =
        "The folder accepted a temporary file, so adding files is allowed, but its removal was not confirmed.";

    private static string Appended(string? warning) => warning is null ? string.Empty : " " + warning;

    /// <summary>
    /// Says that a probe file may remain and where, and whether deletion was refused or simply unconfirmed. Only the cause
    /// differs: neither says anything about permission to add files. The exception text is sanitized and comes last, so a
    /// long one is what the saved copy trims.
    /// </summary>
    private static string CleanupWarning(string probePath, Exception exception)
    {
        var refused = CwaIngestFailure.Describe(exception, CwaIngestStep.Write).IsPermissionRefusal;
        var detail = CwaIngestFailure.Sanitize(exception.Message);
        return $"The temporary probe file may still be in the ingest folder: {probePath}. " +
            (refused ? "Family Librarian was not allowed to delete it." : "Its removal could not be confirmed.") +
            " Delete it by hand if it is there." +
            (detail is null ? string.Empty : $" Technical detail: {detail}");
    }

    private Task<ConnectionTestOutcome> TestSftpAsync(
        CwaSettings settings, bool writeProbe, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.SftpHost) ||
            string.IsNullOrWhiteSpace(settings.SftpUsername) ||
            string.IsNullOrWhiteSpace(settings.SftpIngestPath))
        {
            return Task.FromResult(NotConnected("An SFTP host, username, and ingest path are required."));
        }

        return Task.Run(
            () =>
            {
                string? observedFingerprint = null;
                try
                {
                    var missingCredentialMessage = settings.SftpAuthenticationMode switch
                    {
                        CwaSftpAuthenticationMode.Password when !settings.HasSftpPassword =>
                            "No SFTP password is saved. Enter a password, then save and test again.",
                        CwaSftpAuthenticationMode.PrivateKey when !settings.HasSftpPrivateKey =>
                            "No SFTP private key is saved. Enter a private key, then save and test again.",
                        _ => null
                    };
                    if (missingCredentialMessage is not null)
                    {
                        return NotConnected(missingCredentialMessage);
                    }

                    var credential = ResolveCredential(settings);
                    if (credential is null)
                    {
                        return NotConnected(
                            settings.SftpAuthenticationMode == CwaSftpAuthenticationMode.Password
                                ? "The saved SFTP password can no longer be decrypted. Enter it again, then save and test."
                                : "The saved SFTP private key can no longer be decrypted. Enter it again, then save and test.");
                    }

                    var passphrase = settings.SftpAuthenticationMode == CwaSftpAuthenticationMode.PrivateKey && settings.HasSftpPassphrase
                        ? protector.Unprotect(
                            PublishingSecretPurposes.CwaSftpPassphrase,
                            settings.ProtectedSftpPassphrase!,
                            settings.SftpPassphraseFormatVersion)
                        : null;

                    var authMethod = SftpAuthentication.Create(
                        settings.SftpAuthenticationMode, settings.SftpUsername, credential, passphrase);
                    var connectionInfo = new ConnectionInfo(
                        settings.SftpHost, settings.SftpPort ?? 22, settings.SftpUsername, authMethod);

                    using var client = new SftpClient(connectionInfo);
                    SftpHostKeyTrust.RequireTrustedFingerprint(
                        client,
                        settings.SftpHostKeyFingerprint,
                        fingerprint => observedFingerprint = fingerprint);
                    client.Connect();
                    try
                    {
                        return TestSftpIngestPath(client, settings.SftpIngestPath, writeProbe);
                    }
                    finally
                    {
                        TryDisconnect(client);
                    }
                }
                catch (Exception exception)
                {
                    if (exception is Renci.SshNet.Common.SshConnectionException &&
                        !string.IsNullOrWhiteSpace(observedFingerprint) &&
                        !string.Equals(observedFingerprint, settings.SftpHostKeyFingerprint, StringComparison.Ordinal))
                    {
                        return NotConnected(
                            string.IsNullOrWhiteSpace(settings.SftpHostKeyFingerprint)
                                ? "Trust this SFTP server's SSH host key before connecting."
                                : "The SFTP server's SSH host key has changed. Review and trust the new fingerprint before connecting.",
                            requiresHostKeyTrust: true,
                            observedFingerprint);
                    }

                    if (IsHostResolutionFailure(exception))
                    {
                        return NotConnected(
                            "The configured SFTP host cannot be resolved from the Family Librarian container. " +
                            "Use a LAN IP address or a fully qualified host name that Docker can resolve.");
                    }

                    return NotConnected(
                        $"The SFTP connection failed. {CwaIngestFailure.Describe(exception, CwaIngestStep.Connect).Message}");
                }
            },
            cancellationToken);
    }

    /// <summary>The transport was never reached, so nothing is known about the folder or about permission.</summary>
    private static ConnectionTestOutcome NotConnected(
        string message, bool requiresHostKeyTrust = false, string? fingerprint = null) =>
        new(false, message, requiresHostKeyTrust, fingerprint, new PublishingReadiness(
            PublishingCheckResult.Failed, PublishingCheckResult.Unverified, PublishingCheckResult.Unverified,
            message, "Not checked: the SFTP server was not reached.", "Not checked: the SFTP server was not reached."));

    private static void TryDisconnect(SftpClient client)
    {
        try
        {
            client.Disconnect();
        }
        catch (Exception)
        {
            // The check already has its answer; a failed goodbye must not replace it.
        }
    }

    private static bool IsHostResolutionFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException
                {
                    SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain
                })
            {
                return true;
            }
        }

        return false;
    }

    private static ConnectionTestOutcome TestSftpIngestPath(ISftpClient client, string ingestPath, bool writeProbe)
    {
        const string signedIn = "Connected over SFTP and signed in.";
        var folderFailure = TryOpenSftpFolder(client, ingestPath);
        if (folderFailure is not null)
        {
            return Outcome(
                false,
                $"Connected over SFTP, but the ingest folder could not be opened. {folderFailure.Message}",
                PublishingCheckResult.Passed, PublishingCheckResult.Failed, PublishingCheckResult.Unverified,
                signedIn, folderFailure.Message, "Not checked: the ingest folder could not be opened.");
        }

        if (!writeProbe)
        {
            return Outcome(
                true,
                "Connected over SFTP and found the ingest folder. Whether files can be added was not tested.",
                PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Unverified,
                signedIn, "The configured folder was found and its contents can be listed.", WriteNotTested);
        }

        return WriteSftpProbe(client, ingestPath);
    }

    /// <summary>Opens the folder for reading. Returns null when it exists, is a folder and can be listed.</summary>
    private static CwaIngestFailure? TryOpenSftpFolder(ISftpClient client, string ingestPath)
    {
        try
        {
            if (!client.Exists(ingestPath))
            {
                return CwaIngestFailure.Describe(CwaIngestFailureKind.PathNotFound, CwaIngestStep.OpenFolder);
            }

            if (!client.GetAttributes(ingestPath).IsDirectory)
            {
                return new CwaIngestFailure(
                    CwaIngestFailureKind.PathNotFound,
                    "The configured ingest path is a file, not a folder. Point it at the folder CWA watches.");
            }

            foreach (var _ in client.ListDirectory(ingestPath))
            {
                break;
            }

            return null;
        }
        catch (Exception exception)
        {
            return CwaIngestFailure.Describe(exception, CwaIngestStep.OpenFolder);
        }
    }

    internal static ConnectionTestOutcome WriteSftpProbe(ISftpClient client, string ingestPath)
    {
        const string signedIn = "Connected over SFTP and signed in.";
        const string folderFound = "The configured folder was found and its contents can be listed.";
        var probePath = $"{ingestPath.TrimEnd('/')}/.family-librarian-sftp-write-probe-{Guid.NewGuid():N}.tmp";
        try
        {
            using var content = new MemoryStream(Encoding.UTF8.GetBytes("Family Librarian SFTP write probe."));
            client.UploadFile(content, probePath, canOverride: false);
        }
        catch (Exception exception)
        {
            // Only a refusal is evidence about permission; a dropped connection leaves it unknown. A partial upload is cleaned up.
            var failure = CwaIngestFailure.Describe(exception, CwaIngestStep.Write);
            var leftover = RemoveSftpProbe(client, probePath);
            var message = $"Connected over SFTP, but could not write a temporary probe file. {failure.Message}{Appended(leftover)}";
            return Outcome(
                false, message,
                PublishingCheckResult.Passed, PublishingCheckResult.Passed, WriteResultFor(failure),
                signedIn, folderFound, message, leftover);
        }

        // The server accepted the upload, which is the evidence about adding files. What follows is only about cleaning up.
        bool present;
        try
        {
            present = client.Exists(probePath);
        }
        catch (Exception)
        {
            present = true; // Could not look; the removal below finds out what it can.
        }

        if (!present)
        {
            return Outcome(
                false,
                "Connected over SFTP, but the server did not report the temporary write probe after upload.",
                PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Unverified,
                signedIn, folderFound, "The upload was accepted but could not be confirmed, so permission is not established.");
        }

        var warning = RemoveSftpProbe(client, probePath);
        if (warning is null)
        {
            return Outcome(
                true,
                "Connected over SFTP, found the ingest folder, and wrote then removed a temporary probe file.",
                PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Passed,
                signedIn, folderFound, "A temporary file was written and removed.");
        }

        var unconfirmed = $"{FileAcceptedButNotRemoved} {warning}";
        return Outcome(
            false, unconfirmed,
            PublishingCheckResult.Passed, PublishingCheckResult.Passed, PublishingCheckResult.Passed,
            signedIn, folderFound, unconfirmed, warning);
    }

    /// <summary>Removes the probe, trying twice. Null when it is gone; otherwise a warning saying where it may remain.</summary>
    private static string? RemoveSftpProbe(ISftpClient client, string probePath)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (client.Exists(probePath))
                {
                    client.DeleteFile(probePath);
                }

                return null;
            }
            catch (Exception exception)
            {
                last = exception;
            }
        }

        return CleanupWarning(probePath, last!);
    }

    private string? ResolveCredential(CwaSettings settings) => settings.SftpAuthenticationMode switch
    {
        CwaSftpAuthenticationMode.Password when settings.HasSftpPassword => protector.Unprotect(
            PublishingSecretPurposes.CwaSftpPassword,
            settings.ProtectedSftpPassword!,
            settings.SftpPasswordFormatVersion),
        CwaSftpAuthenticationMode.PrivateKey when settings.HasSftpPrivateKey => protector.Unprotect(
            PublishingSecretPurposes.CwaSftpPrivateKey,
            settings.ProtectedSftpPrivateKey!,
            settings.SftpPrivateKeyFormatVersion),
        _ => null
    };

    private async Task<ConnectionTestOutcome> TestOpdsAsync(CwaSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.OpdsBaseUrl))
        {
            return new ConnectionTestOutcome(true, "No OPDS URL is configured; import verification will be skipped.");
        }

        try
        {
            var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);

            var probeQuery = $"family-librarian-opds-probe-{Guid.NewGuid():N}";
            var requestUri = $"{settings.OpdsBaseUrl.TrimEnd('/')}/opds/search/{Uri.EscapeDataString(probeQuery)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            if (!string.IsNullOrWhiteSpace(settings.OpdsUsername))
            {
                if (!settings.HasOpdsPassword)
                {
                    return new ConnectionTestOutcome(
                        false,
                        "An OPDS username is configured, but no OPDS password is saved.");
                }

                var password = settings.HasOpdsPassword
                    ? protector.Unprotect(
                        PublishingSecretPurposes.CwaOpdsPassword,
                        settings.ProtectedOpdsPassword!,
                        settings.OpdsPasswordFormatVersion)
                    : null;
                if (password is null)
                {
                    return new ConnectionTestOutcome(
                        false,
                        "The saved OPDS password can no longer be decrypted. Enter it again, then save and test.");
                }

                var raw = $"{settings.OpdsUsername}:{password}";
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)));
            }

            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ConnectionTestOutcome(
                    false,
                    $"The OPDS catalog search endpoint responded with status {(int)response.StatusCode}.");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            XDocument document;
            try
            {
                document = XDocument.Parse(body);
            }
            catch (System.Xml.XmlException)
            {
                return new ConnectionTestOutcome(
                    false,
                    "The OPDS catalog search endpoint responded, but not with a valid XML feed.");
            }

            XNamespace atom = "http://www.w3.org/2005/Atom";
            return document.Root?.Name == atom + "feed"
                ? new ConnectionTestOutcome(
                    true,
                    "The OPDS catalog search endpoint authenticated successfully and returned a valid Atom feed.")
                : new ConnectionTestOutcome(
                    false,
                    "The OPDS catalog search endpoint responded, but not with an Atom OPDS feed.");
        }
        catch (HttpRequestException exception)
        {
            return new ConnectionTestOutcome(false, $"The OPDS catalog is unreachable: {exception.Message}");
        }
    }
}
