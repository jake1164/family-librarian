using System.Net;
using System.Text;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class AntiforgeryTokenProviderTests
{
    /// <summary>Two first requests would each set a new cookie, and the token paired with the replaced one would be refused.</summary>
    [TestMethod]
    public async Task CallersNeedingTheFirstTokenAtTheSameTimeShareOneRequest()
    {
        using var handler = new HeldTokenHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var provider = new AntiforgeryTokenProvider(client);

        var first = AttachedTokenAsync(provider);
        var second = AttachedTokenAsync(provider);
        handler.Release(0, "one");

        Assert.AreEqual("one", await first);
        Assert.AreEqual("one", await second);
        Assert.AreEqual("one", await AttachedTokenAsync(provider), "The token is kept for later calls.");
        Assert.AreEqual(1, handler.Requests);
    }

    [TestMethod]
    public async Task OneCallerGivingUpDoesNotCancelTheOthers()
    {
        using var handler = new HeldTokenHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var provider = new AntiforgeryTokenProvider(client);
        using var cancellation = new CancellationTokenSource();

        var abandoned = AttachedTokenAsync(provider, cancellation.Token);
        var waiting = AttachedTokenAsync(provider);
        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);
        handler.Release(0, "one");

        Assert.AreEqual("one", await waiting);
    }

    [TestMethod]
    public async Task ATokenRequestedBeforeSignInIsNotKeptAfterIt()
    {
        using var handler = new HeldTokenHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var provider = new AntiforgeryTokenProvider(client);

        var before = AttachedTokenAsync(provider);
        provider.Invalidate();
        var after = AttachedTokenAsync(provider);
        handler.Release(1, "new");
        Assert.AreEqual("new", await after);
        handler.Release(0, "old");
        await before;

        Assert.AreEqual("new", await AttachedTokenAsync(provider));
        Assert.AreEqual(2, handler.Requests);
    }

    [TestMethod]
    public async Task ARefusedTokenRequestIsTriedAgainNextTime()
    {
        using var handler = new HeldTokenHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var provider = new AntiforgeryTokenProvider(client);

        var anonymous = AttachedTokenAsync(provider);
        handler.Refuse(0);
        Assert.IsNull(await anonymous);

        var signedIn = AttachedTokenAsync(provider);
        handler.Release(1, "one");
        Assert.AreEqual("one", await signedIn);
    }

    private static async Task<string?> AttachedTokenAsync(
        AntiforgeryTokenProvider provider, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/example");
        await provider.AttachAsync(request, cancellationToken);
        return request.Headers.TryGetValues(AntiforgeryTokenProvider.HeaderName, out var values) ? values.Single() : null;
    }

    private sealed class HeldTokenHandler : HttpMessageHandler
    {
        private readonly List<TaskCompletionSource<HttpResponseMessage>> held = [];

        public int Requests => held.Count;

        public void Release(int index, string token) => held[index].SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{"token":"{{token}}"}""", Encoding.UTF8, "application/json")
        });

        public void Refuse(int index) => held[index].SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            held.Add(response);
            return response.Task;
        }
    }
}
