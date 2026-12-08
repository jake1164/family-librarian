using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace FamilyLibrarian.Application.Publishing;

public enum AudiobookshelfFailureKind
{
    /// <summary>HTTP 403 -- Audiobookshelf documents this as "a user with upload permissions is required".</summary>
    PermissionRefused,

    /// <summary>HTTP 401 -- the token was not accepted.</summary>
    NotAuthenticated,

    /// <summary>HTTP 404 -- the configured library or folder was not found.</summary>
    TargetNotFound,

    /// <summary>HTTP 413 -- normally a reverse proxy's body-size limit, never Audiobookshelf itself.</summary>
    RequestTooLarge,

    /// <summary>Any other 4xx: the request was refused before anything was stored.</summary>
    Rejected,

    /// <summary>5xx: Audiobookshelf answered, but the answer does not say whether the files were kept.</summary>
    ServerError,

    TimedOut,

    /// <summary>The connection broke mid-request (reset, broken pipe, truncated response).</summary>
    Interrupted,

    /// <summary>The connection was never established, so nothing was sent.</summary>
    Unreachable,

    NotConfigured,
    Other
}

/// <summary>
/// What an Audiobookshelf upload failure means and what to do about it, in words an administrator can act on.
/// </summary>
/// <param name="OutcomeUncertain">
/// True when the upload may have reached Audiobookshelf even though it reported or suffered a failure. Only a certain
/// failure may be retried by simply uploading again; an uncertain one is held for review so a lost response never
/// becomes a duplicate library item.
/// </param>
/// <param name="Message">
/// The sanitized message stored on the delivery: the cause, the recovery action, then the technical detail. It never
/// contains the API token, an authorization header or credentials embedded in a URL.
/// </param>
public sealed partial record AudiobookshelfFailure(AudiobookshelfFailureKind Kind, bool OutcomeUncertain, string Message)
{
    private const int MaxMessageLength = 1_800;
    private const int MaxDetailLength = 300;

    private const string UncertainTail =
        " It is not known whether the upload arrived, so nothing will be uploaded again automatically. " +
        "Recheck looks for it in the library; if it never appears, choose Retry publishing and confirm that a duplicate is acceptable.";

    [GeneratedRegex(@"(?i)(bearer|token|apikey|api_key|authorization)\s*[:=]?\s*[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex SecretPattern();

    [GeneratedRegex(@"(?<=://)[^/\s@]+@")]
    private static partial Regex UrlCredentialsPattern();

    /// <summary>Classifies the answer Audiobookshelf gave to an upload that did not succeed.</summary>
    public static AudiobookshelfFailure FromResult(AudiobookshelfUploadResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.HttpStatus is not { } status)
        {
            // Nothing was sent (not configured, token unreadable): the producer's own sentence is the explanation.
            var error = Sanitize(result.Error, MaxMessageLength) ?? "The upload failed.";
            return new AudiobookshelfFailure(AudiobookshelfFailureKind.NotConfigured, false, error);
        }

        var detail = Detail($"HTTP {status}", result.ServerMessage);
        return status switch
        {
            403 => Certain(
                AudiobookshelfFailureKind.PermissionRefused,
                "Audiobookshelf refused the upload (HTTP 403). It answers this way when the API token's user does not have the " +
                "Can Upload permission; a proxy in front of Audiobookshelf can also refuse. In Audiobookshelf, enable Can Upload " +
                "for the user that owns the token, then choose Retry publishing.",
                detail),
            401 => Certain(
                AudiobookshelfFailureKind.NotAuthenticated,
                "Audiobookshelf did not accept the API token (HTTP 401). Replace the token in Publishing settings and test the " +
                "connection, then choose Retry publishing.",
                detail),
            404 => Certain(
                AudiobookshelfFailureKind.TargetNotFound,
                "Audiobookshelf could not find the configured library or folder (HTTP 404). Check them in Publishing settings " +
                "and test the connection, then choose Retry publishing.",
                detail),
            413 => Certain(
                AudiobookshelfFailureKind.RequestTooLarge,
                "The upload was refused as too large (HTTP 413), which is normally a reverse proxy's request-size limit rather " +
                "than Audiobookshelf. Raise that limit, then choose Retry publishing.",
                detail),
            >= 500 => Uncertain(
                AudiobookshelfFailureKind.ServerError,
                $"Audiobookshelf reported a server error (HTTP {status}). For HTTP 500 it uses the same answer when the upload " +
                "folder already exists, so the item may already be there.",
                detail),
            _ => Certain(
                AudiobookshelfFailureKind.Rejected,
                $"Audiobookshelf rejected the upload (HTTP {status}) before storing anything. Check the technical detail, " +
                "then choose Retry publishing.",
                detail)
        };
    }

    /// <summary>
    /// Classifies an exception thrown while talking to Audiobookshelf. <paramref name="uploadAttempted"/> says whether the
    /// request that failed could already have delivered bytes: when it could, the outcome is uncertain unless the failure
    /// proves the connection was never made. A broken pipe is reported as an interrupted connection and is deliberately
    /// never read as a missing permission.
    /// </summary>
    public static AudiobookshelfFailure FromException(
        Exception exception, bool uploadAttempted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var detail = Detail(exception.GetType().Name, DescribeExceptionChain(exception));

        if (IsTimeout(exception, cancellationToken))
        {
            return uploadAttempted
                ? Uncertain(
                    AudiobookshelfFailureKind.TimedOut,
                    "Audiobookshelf did not finish answering within the time limit.",
                    detail)
                : Certain(
                    AudiobookshelfFailureKind.TimedOut,
                    "Audiobookshelf did not answer within the time limit, so nothing was uploaded. Check that it is running and " +
                    "reachable, then choose Retry publishing.",
                    detail);
        }

        if (exception is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError })
        {
            return Certain(
                AudiobookshelfFailureKind.Unreachable,
                "Family Librarian could not connect to Audiobookshelf, so nothing was uploaded. Check that Audiobookshelf is " +
                "running and the base URL is right, test the connection, then choose Retry publishing.",
                detail);
        }

        if (!uploadAttempted)
        {
            return Certain(
                AudiobookshelfFailureKind.Other,
                "The upload could not be started, so nothing was sent. Check the technical detail, then choose Retry publishing.",
                detail);
        }

        return IsConnectionBreak(exception)
            ? Uncertain(
                AudiobookshelfFailureKind.Interrupted,
                "The connection to Audiobookshelf was interrupted during the upload (for example a reset or a broken pipe). " +
                "That does not show a missing permission.",
                detail)
            : Uncertain(
                AudiobookshelfFailureKind.Other,
                "Publishing stopped unexpectedly after the upload was sent.",
                detail);
    }

    /// <summary>A delivery found still "uploading" with nobody uploading it: the previous pass never recorded an answer.</summary>
    public static AudiobookshelfFailure LostUpload() => Uncertain(
        AudiobookshelfFailureKind.Interrupted,
        "The previous attempt to publish this file ended before Audiobookshelf's answer was recorded (for example the application restarted during the upload).",
        "no answer was recorded");

    /// <summary>More than one item sits where this upload would be stored (or one that is nearly it), so none can be called ours.</summary>
    public static AudiobookshelfFailure AmbiguousUpload(string? detail = null) => new(
        AudiobookshelfFailureKind.Other,
        true,
        Compose(
            "More than one item in the Audiobookshelf library is stored where this upload would go, or is named almost like it, so it " +
            "cannot be told which one is ours. Nothing will be uploaded. Remove the extra copies in Audiobookshelf, then choose Recheck.",
            Detail("evidence", detail)));

    /// <summary>The library cannot be read reliably enough to say whether this upload landed.</summary>
    public static AudiobookshelfFailure UploadIdentityUnreliable(string? detail) => new(
        AudiobookshelfFailureKind.Other,
        true,
        Compose(
            "Family Librarian cannot reliably tell whether this upload reached Audiobookshelf, so it is held and nothing will be " +
            "uploaded. Check Audiobookshelf for the item yourself; choose Recheck once the cause below is dealt with.",
            Detail("evidence", detail)));

    /// <summary>A delivery recorded before the destination and name of an upload were kept: it cannot be matched safely.</summary>
    public static AudiobookshelfFailure UploadIdentityMissing() => new(
        AudiobookshelfFailureKind.Other,
        true,
        "This delivery was recorded before Family Librarian kept where and as what an upload was sent, so it cannot be matched " +
        "against the Audiobookshelf library safely. It is held and nothing will be uploaded. Check Audiobookshelf for the item yourself.");

    /// <summary>The settings no longer point at the server, library and folder the held upload was sent to.</summary>
    public static AudiobookshelfFailure DestinationChanged() => new(
        AudiobookshelfFailureKind.Other,
        true,
        "The Audiobookshelf server, library or upload folder was changed after this upload was sent, and the upload is not known to " +
        "have failed. It is held and nothing will be uploaded to the new destination. Restore the original destination in " +
        "Publishing settings and choose Recheck, or check the original library yourself.");

    /// <summary>Audiobookshelf is not fully configured, so nothing was sent.</summary>
    public static AudiobookshelfFailure NotConfigured() => Certain(
        AudiobookshelfFailureKind.NotConfigured,
        "Audiobookshelf is not fully configured, so nothing was uploaded. Complete the server address, library, folder and API token in Publishing settings, then choose Retry publishing.",
        "not configured");

    /// <summary>The check of a held delivery could not finish; the delivery stays held and the next Recheck tries again.</summary>
    public static AudiobookshelfFailure HeldCheckFailed(Exception exception) => new(
        AudiobookshelfFailureKind.Other,
        true,
        Compose(
            "Family Librarian could not finish checking this delivery, so it is still held for review and nothing was uploaded. " +
            "Choose Recheck to try again.",
            Detail(exception.GetType().Name, DescribeExceptionChain(exception))));

    /// <summary>A single-line, bounded, secret-free rendering of text that came from outside.</summary>
    public static string? Sanitize(string? value, int maxLength = MaxDetailLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(value.Length);
        var lastWasSpace = true;
        foreach (var character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            builder.Append(character);
            lastWasSpace = false;
        }

        var cleaned = SecretPattern().Replace(UrlCredentialsPattern().Replace(builder.ToString().Trim(), string.Empty), "[redacted]");
        if (cleaned.Length == 0)
        {
            return null;
        }

        return cleaned.Length <= maxLength ? cleaned : cleaned[..(maxLength - 3)] + "...";
    }

    private static AudiobookshelfFailure Certain(AudiobookshelfFailureKind kind, string text, string detail) =>
        new(kind, false, Compose(text, detail));

    private static AudiobookshelfFailure Uncertain(AudiobookshelfFailureKind kind, string text, string detail) =>
        new(kind, true, Compose(text + UncertainTail, detail));

    private static string Compose(string text, string detail)
    {
        var message = $"{text} Technical detail: {detail}";
        return message.Length <= MaxMessageLength ? message : message[..(MaxMessageLength - 3)] + "...";
    }

    private static string Detail(string prefix, string? text) =>
        Sanitize(text) is { } clean ? $"{prefix} - {clean}" : prefix;

    private static string DescribeExceptionChain(Exception exception) =>
        string.Join(" / ", Chain(exception).Take(3).Select(link => link.Message));

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }

    /// <summary>
    /// <c>HttpClient.Timeout</c> surfaces as a <see cref="TaskCanceledException"/> wrapping a <see cref="TimeoutException"/>;
    /// the same exception type also means the caller cancelled, which is not a timeout.
    /// </summary>
    private static bool IsTimeout(Exception exception, CancellationToken cancellationToken) =>
        Chain(exception).Any(link => link is TimeoutException) ||
        exception is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    private static bool IsConnectionBreak(Exception exception) =>
        Chain(exception).Any(link => link is IOException or SocketException or
            HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded or HttpRequestError.InvalidResponse });
}
