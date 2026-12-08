using FamilyLibrarian.Application.Publishing;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

/// <summary>What each kind of Audiobookshelf upload failure means, and what the administrator is told to do about it.</summary>
[TestClass]
public sealed class AudiobookshelfPublishFailureTests
{
    [TestMethod]
    [DataRow(403, AudiobookshelfFailureKind.PermissionRefused, false, "Can Upload")]
    [DataRow(401, AudiobookshelfFailureKind.NotAuthenticated, false, "API token")]
    [DataRow(404, AudiobookshelfFailureKind.TargetNotFound, false, "library or folder")]
    [DataRow(413, AudiobookshelfFailureKind.RequestTooLarge, false, "reverse proxy")]
    [DataRow(400, AudiobookshelfFailureKind.Rejected, false, "rejected the upload (HTTP 400)")]
    [DataRow(500, AudiobookshelfFailureKind.ServerError, true, "already exists")]
    [DataRow(502, AudiobookshelfFailureKind.ServerError, true, "HTTP 502")]
    public void EachHttpStatusIsExplainedAndOnlyServerErrorsAreUncertain(
        int status, AudiobookshelfFailureKind kind, bool uncertain, string expectedText)
    {
        var failure = AudiobookshelfFailure.FromResult(new AudiobookshelfUploadResult(false, null, "x", status, "body"));

        Assert.AreEqual(kind, failure.Kind);
        Assert.AreEqual(uncertain, failure.OutcomeUncertain);
        StringAssert.Contains(failure.Message, expectedText);
        StringAssert.Contains(failure.Message, $"HTTP {status}");
        Assert.IsLessThanOrEqualTo(2000, failure.Message.Length);
    }

    [TestMethod]
    public void EveryCertainFailureNamesTheRecoveryActionAndEveryUncertainOneExplainsWhyNothingIsResent()
    {
        foreach (var status in new[] { 400, 401, 403, 404, 413 })
        {
            StringAssert.Contains(AudiobookshelfFailure.FromResult(new(false, null, "x", status)).Message, "Retry publishing");
        }

        var uncertain = AudiobookshelfFailure.FromResult(new(false, null, "x", 500)).Message;
        StringAssert.Contains(uncertain, "nothing will be uploaded again automatically");
        StringAssert.Contains(uncertain, "Recheck");
    }

    [TestMethod]
    public void AResultWithNoStatusKeepsTheProducersSentenceBecauseNothingWasSent()
    {
        var failure = AudiobookshelfFailure.FromResult(new AudiobookshelfUploadResult(false, null, "Audiobookshelf is not fully configured."));

        Assert.IsFalse(failure.OutcomeUncertain);
        Assert.AreEqual("Audiobookshelf is not fully configured.", failure.Message);
    }

    [TestMethod]
    public void AnHttpClientTimeoutIsATimeoutButTheCallersOwnCancellationIsNot()
    {
        var timeout = new TaskCanceledException("canceled", new TimeoutException());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.AreEqual(AudiobookshelfFailureKind.TimedOut, AudiobookshelfFailure.FromException(timeout, true, CancellationToken.None).Kind);
        Assert.IsTrue(AudiobookshelfFailure.FromException(timeout, true, CancellationToken.None).OutcomeUncertain);
        Assert.IsFalse(AudiobookshelfFailure.FromException(timeout, false, CancellationToken.None).OutcomeUncertain, "Before any upload nothing was sent.");
        Assert.AreNotEqual(
            AudiobookshelfFailureKind.TimedOut,
            AudiobookshelfFailure.FromException(new OperationCanceledException(cancelled.Token), true, cancelled.Token).Kind);
    }

    [TestMethod]
    [DataRow(HttpRequestError.NameResolutionError)]
    [DataRow(HttpRequestError.ConnectionError)]
    [DataRow(HttpRequestError.SecureConnectionError)]
    [DataRow(HttpRequestError.ProxyTunnelError)]
    public void AFailureToConnectProvesNothingWasSentSoItIsSafeToRetry(HttpRequestError error)
    {
        var failure = AudiobookshelfFailure.FromException(new HttpRequestException(error, "no connection"), true, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfFailureKind.Unreachable, failure.Kind);
        Assert.IsFalse(failure.OutcomeUncertain);
    }

    [TestMethod]
    [DataRow(HttpRequestError.ResponseEnded)]
    [DataRow(HttpRequestError.InvalidResponse)]
    [DataRow(HttpRequestError.Unknown)]
    public void AConnectionThatBrokeAfterTheUploadWasSentIsUncertain(HttpRequestError error)
    {
        var failure = AudiobookshelfFailure.FromException(
            new HttpRequestException(error, "broke", new IOException("Broken pipe")), true, CancellationToken.None);

        Assert.AreEqual(AudiobookshelfFailureKind.Interrupted, failure.Kind);
        Assert.IsTrue(failure.OutcomeUncertain);
        Assert.IsFalse(failure.Message.Contains("Can Upload", StringComparison.Ordinal), "A broken pipe is never read as a missing permission.");
    }

    [TestMethod]
    public void AnUnexpectedExceptionAfterTheUploadWasSentIsUncertainAndBeforeItIsNot()
    {
        var exception = new InvalidOperationException("database unavailable");

        Assert.IsTrue(AudiobookshelfFailure.FromException(exception, true, CancellationToken.None).OutcomeUncertain);
        Assert.IsFalse(AudiobookshelfFailure.FromException(exception, false, CancellationToken.None).OutcomeUncertain);
    }

    [TestMethod]
    public void TechnicalDetailIsKeptButBoundedSingleLineAndFreeOfSecrets()
    {
        var hostile = "line one\r\nline two " + new string('x', 5000) + " Authorization: Bearer abcdef0123456789 https://u:pw@abs.example/x token=0123456789abcdef";

        var failure = AudiobookshelfFailure.FromResult(new AudiobookshelfUploadResult(false, null, "x", 400, hostile));

        Assert.IsFalse(failure.Message.Contains('\n'));
        Assert.IsFalse(failure.Message.Contains("abcdef0123456789", StringComparison.Ordinal));
        Assert.IsLessThanOrEqualTo(2000, failure.Message.Length);
        StringAssert.Contains(failure.Message, "line one line two");
    }

    [TestMethod]
    public void UrlCredentialsAreRemovedFromDiagnostics()
    {
        var text = AudiobookshelfFailure.Sanitize("failed at https://admin:s3cret@abs.example/api/upload");

        Assert.AreEqual("failed at https://abs.example/api/upload", text);
    }
}
