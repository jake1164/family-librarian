using System.Net;
using FamilyLibrarian.Infrastructure.Setup;

namespace FamilyLibrarian.Infrastructure.Tests.Setup;

[TestClass]
public sealed class AudiobookshelfAuthenticationProbeTests
{
    [TestMethod]
    [DataRow("[\"local\"]", true, false)]
    [DataRow("[\"openid\"]", false, true)]
    [DataRow("[\"local\",\"openid\"]", true, true)]
    public async Task ReadsOnlyAdvertisedMethodsWithoutCredentials(string methods, bool local, bool openId)
    {
        var handler = new Handler($$"""{"isInit":true,"authMethods":{{methods}},"authFormData":{"authOpenIDButtonText":"Login with Family"},"secret":"never-project"}""");
        var probe = new AudiobookshelfAuthenticationProbe(new Factory(handler), new Clock());
        var result = await probe.GetAsync("https://internal.example.org/abs/", CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual(local, result.LocalEnabled);
        Assert.AreEqual(openId, result.OpenIdEnabled);
        Assert.AreEqual(openId ? "Login with Family" : "Login with OpenId", result.OpenIdButtonText);
        Assert.AreEqual("https://internal.example.org/abs/status", handler.Uri);
        Assert.IsNull(handler.Authorization);
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("{\"isInit\":false,\"authMethods\":[\"local\"]}")]
    [DataRow("{\"isInit\":true}")]
    [DataRow("{\"isInit\":true,\"authMethods\":\"local\"}")]
    [DataRow("{\"isInit\":true,\"authMethods\":[\"unknown\",null,42]}")]
    public async Task MissingOrUnexpectedCapabilitiesDoNotInventALoginMethod(string json)
    {
        var probe = new AudiobookshelfAuthenticationProbe(new Factory(new Handler(json)), new Clock());
        Assert.IsNull(await probe.GetAsync("https://abs.example.org", CancellationToken.None));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    [DataRow(HttpStatusCode.Unauthorized)]
    public async Task UnavailableServersOfferNoConnectionGuide(HttpStatusCode status)
    {
        var probe = new AudiobookshelfAuthenticationProbe(new Factory(new Handler("{}", status)), new Clock());
        Assert.IsNull(await probe.GetAsync("https://abs.example.org", CancellationToken.None));
    }

    [TestMethod]
    public async Task CacheExpiresAndChangingTheServerNeverReusesTheOldMethods()
    {
        var handler = new Handler("""{"isInit":true,"authMethods":["local"]}""");
        var clock = new Clock();
        var probe = new AudiobookshelfAuthenticationProbe(new Factory(handler), clock);
        await probe.GetAsync("https://one.example.org", CancellationToken.None);
        await probe.GetAsync("https://one.example.org/", CancellationToken.None);
        Assert.AreEqual(1, handler.Calls);
        await probe.GetAsync("https://two.example.org", CancellationToken.None);
        Assert.AreEqual(2, handler.Calls);
        clock.UtcNow = clock.UtcNow.AddSeconds(31);
        await probe.GetAsync("https://two.example.org", CancellationToken.None);
        Assert.AreEqual(3, handler.Calls);
    }

    [TestMethod]
    public async Task NetworkTimeoutIsUnavailableButCallerCancellationIsPreserved()
    {
        var handler = new Handler("{}") { ThrowCancellation = true };
        var probe = new AudiobookshelfAuthenticationProbe(new Factory(handler), new Clock());
        Assert.IsNull(await probe.GetAsync("https://abs.example.org", CancellationToken.None));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => probe.GetAsync("https://other.example.org", cancel.Token));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Handler(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Uri { get; private set; }
        public string? Authorization { get; private set; }
        public bool ThrowCancellation { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Uri = request.RequestUri?.AbsoluteUri;
            Authorization = request.Headers.Authorization?.ToString();
            if (ThrowCancellation) throw new OperationCanceledException(cancellationToken);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }
    }
}
