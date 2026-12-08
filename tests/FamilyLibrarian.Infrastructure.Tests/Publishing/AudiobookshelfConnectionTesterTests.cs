using System.Net;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Publishing;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

/// <summary>
/// The Audiobookshelf connection test reports reaching the server, opening the library and the account's upload permission
/// as separate results, using read-only requests only (77-10 / Q12).
/// </summary>
[TestClass]
public sealed class AudiobookshelfConnectionTesterTests
{
    private const string Me = """{"type":"user","isActive":true,"permissions":{"download":true,"update":false,"delete":false,"upload":%UPLOAD%}}""";

    [TestMethod]
    public async Task AReadCapableAccountWithoutUploadPermissionStillConnectsButUploadPermissionFails()
    {
        var handler = new RoutedHandler { Library = (HttpStatusCode.OK, "{}"), MeBody = Me.Replace("%UPLOAD%", "false") };

        var outcome = await TestAsync(handler);

        Assert.IsTrue(outcome.Succeeded, "The connection and library read passed.");
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.Connection);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness.LibraryAccess);
        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness.UploadPermission);
        StringAssert.Contains(outcome.Message, "uploads will be refused");
        StringAssert.Contains(outcome.Readiness.UploadPermissionDetail, "Can Upload");
    }

    [TestMethod]
    public async Task AnAccountThatStatesItMayUploadPassesTheUploadCheckWithoutUploadingAnything()
    {
        var handler = new RoutedHandler { Library = (HttpStatusCode.OK, "{}"), MeBody = Me.Replace("%UPLOAD%", "true") };

        var outcome = await TestAsync(handler);

        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.UploadPermission);
        Assert.IsNotEmpty(handler.Methods);
        Assert.IsTrue(handler.Methods.All(method => method == "GET"), "Only reads are ever sent.");
        Assert.IsFalse(handler.Paths.Any(path => path.Contains("upload", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    [DataRow("""{"type":"user","permissions":{"download":true}}""")]
    [DataRow("""{"type":"admin"}""")]
    [DataRow("""{"permissions":{"upload":"yes"}}""")]
    [DataRow("not json")]
    public async Task APermissionAudiobookshelfDoesNotStateClearlyIsUnverifiedNeverPassed(string meBody)
    {
        var handler = new RoutedHandler { Library = (HttpStatusCode.OK, "{}"), MeBody = meBody };

        var outcome = await TestAsync(handler);

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness!.UploadPermission);
        StringAssert.Contains(outcome.Message, "unverified");
    }

    [TestMethod]
    public async Task AnAccountThatCannotBeReadIsUnverifiedRatherThanAssumedAllowed()
    {
        var handler = new RoutedHandler { Library = (HttpStatusCode.OK, "{}"), MeStatus = HttpStatusCode.Forbidden, MeBody = "no" };

        var outcome = await TestAsync(handler);

        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness!.UploadPermission);
        Assert.IsTrue(outcome.Succeeded);
    }

    [TestMethod]
    public async Task AnInactiveAccountFailsTheUploadCheck()
    {
        var handler = new RoutedHandler
        {
            Library = (HttpStatusCode.OK, "{}"),
            MeBody = """{"isActive":false,"permissions":{"upload":true}}"""
        };

        var outcome = await TestAsync(handler);

        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness!.UploadPermission);
    }

    [TestMethod]
    public async Task ARejectedTokenFailsTheConnectionAndLeavesTheOtherChecksUnverified()
    {
        var handler = new RoutedHandler { Library = (HttpStatusCode.Unauthorized, "") };

        var outcome = await TestAsync(handler);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness!.Connection);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.LibraryAccess);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.UploadPermission);
        Assert.AreEqual(1, handler.Paths.Count, "The account is not read once sign-in has failed.");
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task AMissingOrForbiddenLibraryIsALibraryAccessFailureNotAConnectionFailure(HttpStatusCode status)
    {
        var handler = new RoutedHandler { Library = (status, "") };

        var outcome = await TestAsync(handler);

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(PublishingCheckResult.Passed, outcome.Readiness!.Connection, "The token was accepted.");
        Assert.AreEqual(PublishingCheckResult.Failed, outcome.Readiness.LibraryAccess);
        Assert.AreEqual(PublishingCheckResult.Unverified, outcome.Readiness.UploadPermission);
    }

    [TestMethod]
    public async Task AnUnreachableServerAndATimeoutBothFailTheConnection()
    {
        var unreachable = await TestAsync(new RoutedHandler { Throw = new HttpRequestException("Connection refused") });
        var timeout = await TestAsync(new RoutedHandler { Throw = new TaskCanceledException("t", new TimeoutException()) });

        Assert.AreEqual(PublishingCheckResult.Failed, unreachable.Readiness!.Connection);
        StringAssert.Contains(unreachable.Message, "unreachable");
        Assert.AreEqual(PublishingCheckResult.Failed, timeout.Readiness!.Connection);
        StringAssert.Contains(timeout.Message, "did not answer");
    }

    [TestMethod]
    public async Task ANotConfiguredDestinationReportsNoReadinessBecauseNothingWasTested()
    {
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);

        var outcome = await new AudiobookshelfConnectionTester(new Factory(new RoutedHandler()), new Protector())
            .TestAsync(settings, CancellationToken.None);

        Assert.IsFalse(outcome.Succeeded);
        Assert.IsNull(outcome.Readiness);
    }

    private static Task<FamilyLibrarian.Application.Publishing.ConnectionTestOutcome> TestAsync(RoutedHandler handler)
    {
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);
        settings.SetSettings("https://abs.example/audiobookshelf", null, "lib1", "folder1", null, DateTimeOffset.UtcNow);
        settings.SetApiToken("token", 1, null, null, DateTimeOffset.UtcNow);
        return new AudiobookshelfConnectionTester(new Factory(handler), new Protector()).TestAsync(settings, CancellationToken.None);
    }

    private sealed class RoutedHandler : HttpMessageHandler
    {
        public (HttpStatusCode Status, string Body) Library { get; set; } = (HttpStatusCode.OK, "{}");

        public HttpStatusCode MeStatus { get; set; } = HttpStatusCode.OK;

        public string MeBody { get; set; } = "{}";

        public Exception? Throw { get; set; }

        public List<string> Methods { get; } = [];

        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method.Method);
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (Throw is not null)
            {
                return Task.FromException<HttpResponseMessage>(Throw);
            }

            var isMe = request.RequestUri.AbsolutePath.EndsWith("/api/me", StringComparison.Ordinal);
            var (status, body) = isMe ? (MeStatus, MeBody) : Library;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Protector : ICredentialProtector
    {
        public int FormatVersion => 1;

        public string Protect(string providerId, string plaintext) => plaintext;

        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }
}
