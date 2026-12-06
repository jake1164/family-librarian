using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace FamilyLibrarian.Application.Publishing;

public enum CwaIngestFailureKind
{
    /// <summary>The destination answered and said no: a filesystem or SFTP permission refusal.</summary>
    PermissionRefused,

    /// <summary>SFTP rejected the sign-in.</summary>
    NotAuthenticated,

    /// <summary>The ingest folder does not exist where the settings say it should.</summary>
    PathNotFound,

    /// <summary>The destination has no room left.</summary>
    StorageFull,

    /// <summary>The destination could not be reached at all, or the connection broke.</summary>
    Unreachable,

    TimedOut,
    Other
}

/// <summary>Which step of reaching the ingest folder failed, so the same exception type can be explained in context.</summary>
public enum CwaIngestStep
{
    /// <summary>Reaching the transport and signing in (SFTP only).</summary>
    Connect,

    /// <summary>Opening the configured ingest folder for reading.</summary>
    OpenFolder,

    /// <summary>Adding a file to the ingest folder.</summary>
    Write
}

/// <summary>
/// What a failure to reach or write CWA's ingest folder means and what to do about it. A permission refusal, a missing
/// folder and a transport failure are kept apart because each has a different fix, and only the first says anything
/// about permission.
/// </summary>
/// <param name="Message">
/// Cause, then recovery action, then a short technical detail. Credentials embedded in a URL, bearer-style tokens and
/// control characters are removed and the detail is bounded.
/// </param>
public sealed partial record CwaIngestFailure(CwaIngestFailureKind Kind, string Message)
{
    private const int MaxDetailLength = 300;

    [GeneratedRegex(@"(?i)(password|passphrase|bearer|token|apikey|api_key|authorization|secret)\s*[:=]?\s*[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex SecretPattern();

    [GeneratedRegex(@"(?<=://)[^/\s@]+@")]
    private static partial Regex UrlCredentialsPattern();

    /// <summary>True only for a refusal: the destination was reached and declined, which is evidence about permission.</summary>
    public bool IsPermissionRefusal => Kind == CwaIngestFailureKind.PermissionRefused;

    /// <summary>Describes a failure the caller already understands, with no exception text to show.</summary>
    public static CwaIngestFailure Describe(CwaIngestFailureKind kind, CwaIngestStep step) =>
        new(kind, Cause(kind, step));

    public static CwaIngestFailure Describe(Exception exception, CwaIngestStep step)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var kind = Classify(exception);
        var detail = Sanitize(exception.Message);
        var technical = string.IsNullOrEmpty(detail) ? string.Empty : $" Technical detail: {detail}";
        return new CwaIngestFailure(kind, Cause(kind, step) + technical);
    }

    /// <summary>Sanitizes free text for display: no credentials, no control characters, bounded length.</summary>
    public static string? Sanitize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = UrlCredentialsPattern().Replace(text, string.Empty);
        cleaned = SecretPattern().Replace(cleaned, "$1 [removed]");
        var builder = new StringBuilder(cleaned.Length);
        foreach (var character in cleaned)
        {
            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        var result = Regex.Replace(builder.ToString(), @"\s{2,}", " ").Trim();
        return result.Length <= MaxDetailLength ? result : result[..MaxDetailLength] + "…";
    }

    private static string Cause(CwaIngestFailureKind kind, CwaIngestStep step) => (kind, step) switch
    {
        (CwaIngestFailureKind.NotAuthenticated, _) =>
            "The destination rejected the sign-in. Check the SFTP username and the saved password or private key, and that " +
            "the account is allowed to sign in on the CWA host.",
        (CwaIngestFailureKind.PermissionRefused, CwaIngestStep.Write) =>
            "The ingest folder refused the write: the account Family Librarian uses does not have permission to add files " +
            "there (or the folder is mounted read-only). Give that account write access to the folder, then try again.",
        (CwaIngestFailureKind.PermissionRefused, _) =>
            "The destination refused access to the ingest folder: the account Family Librarian uses may not open it. " +
            "Give that account read access to the folder, then test again.",
        (CwaIngestFailureKind.PathNotFound, _) =>
            "The ingest folder was not found. Check the path in Publishing settings (for a local path, also that the folder is " +
            "mounted into the Family Librarian container).",
        (CwaIngestFailureKind.StorageFull, _) =>
            "The destination is out of space. Free space on the CWA ingest volume, then try again.",
        (CwaIngestFailureKind.TimedOut, _) =>
            "The destination did not answer in time. Check that it is running and reachable from Family Librarian, then try " +
            "again. This says nothing about permissions.",
        (CwaIngestFailureKind.Unreachable, CwaIngestStep.Connect) =>
            "The destination could not be reached from Family Librarian. Check the host, port and firewall, and that the " +
            "server is running. This says nothing about permissions.",
        (CwaIngestFailureKind.Unreachable, _) =>
            "The connection to the destination was lost part-way. Check the connection, then try again. This says nothing " +
            "about permissions.",
        (_, CwaIngestStep.Connect) => "The connection to the destination failed.",
        (_, CwaIngestStep.OpenFolder) => "The ingest folder could not be opened.",
        _ => "Writing to the ingest folder failed."
    };

    private static CwaIngestFailureKind Classify(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (TryClassify(current) is { } kind)
            {
                return kind;
            }
        }

        return CwaIngestFailureKind.Other;
    }

    private static CwaIngestFailureKind? TryClassify(Exception exception)
    {
        // The SFTP library is a vendor SDK this layer may not reference, so its exceptions are recognised by name.
        // CwaIngestFailureTests in the infrastructure tests construct the real types to keep these names honest.
        switch (exception.GetType().Name)
        {
            case "SftpPermissionDeniedException":
                return CwaIngestFailureKind.PermissionRefused;
            case "SftpPathNotFoundException":
                return CwaIngestFailureKind.PathNotFound;
            case "SshAuthenticationException":
                return CwaIngestFailureKind.NotAuthenticated;
            case "SshOperationTimeoutException":
                return CwaIngestFailureKind.TimedOut;
            case "SshConnectionException" or "ProxyException":
                return CwaIngestFailureKind.Unreachable;
        }

        return exception switch
        {
            UnauthorizedAccessException => CwaIngestFailureKind.PermissionRefused,
            DirectoryNotFoundException or FileNotFoundException => CwaIngestFailureKind.PathNotFound,
            TimeoutException => CwaIngestFailureKind.TimedOut,
            SocketException => CwaIngestFailureKind.Unreachable,
            IOException io when IsStorageFull(io) => CwaIngestFailureKind.StorageFull,
            IOException io when io.Message.Contains("read-only file system", StringComparison.OrdinalIgnoreCase) =>
                CwaIngestFailureKind.PermissionRefused,
            _ => null
        };
    }

    // ERROR_DISK_FULL / ERROR_HANDLE_DISK_FULL on Windows, ENOSPC's message on Unix.
    private static bool IsStorageFull(IOException exception) =>
        exception.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) ||
        exception.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase);
}
