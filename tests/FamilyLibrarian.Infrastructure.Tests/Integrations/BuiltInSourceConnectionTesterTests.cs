using System.Net;
using System.Text;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Infrastructure.Integrations;
using FamilyLibrarian.Infrastructure.LibriVox;
using FamilyLibrarian.Infrastructure.Providers;

namespace FamilyLibrarian.Infrastructure.Tests.Integrations;

[TestClass]
public sealed class BuiltInSourceConnectionTesterTests
{
    [TestMethod]
    [DataRow(HttpStatusCode.OK, "{\"books\":[]}", true)]
    [DataRow(HttpStatusCode.OK, "{\"error\":\"maintenance\"}", false)]
    [DataRow(HttpStatusCode.OK, "<html></html>", false)]
    [DataRow(HttpStatusCode.ServiceUnavailable, "", false)]
    public async Task LibriVoxIsHealthyOnlyWhenItsCatalogAnswers(HttpStatusCode status, string body, bool healthy)
    {
        using var client = new HttpClient(new StubHandler(status, body)) { BaseAddress = new Uri("https://librivox.test/") };

        var outcome = await Tester(client, catalogReady: false).TestAsync(ProviderRegistry.LibriVoxProviderId, CancellationToken.None);

        Assert.AreEqual(healthy, outcome.Succeeded, outcome.Message);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task GutenbergIsHealthyWhenItsLocalCatalogCanBeSearched(bool ready)
    {
        // The handler fails the test if the check goes to the network at all.
        using var client = new HttpClient(new StubHandler(HttpStatusCode.InternalServerError, "")) { BaseAddress = new Uri("https://librivox.test/") };

        var outcome = await Tester(client, ready).TestAsync(ProviderRegistry.GutenbergProviderId, CancellationToken.None);

        Assert.AreEqual(ready, outcome.Succeeded, outcome.Message);
    }

    private static BuiltInSourceConnectionTester Tester(HttpClient client, bool catalogReady) =>
        new(new StubCatalog(catalogReady), new LibriVoxApiClient(client, new LibriVoxRequestThrottle(TimeProvider.System)));

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private sealed class StubCatalog(bool ready) : IGutenbergCatalog
    {
        public Task<GutenbergCatalogStatus> GetStatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new GutenbergCatalogStatus(ready, null, null, null, ready ? 3 : 0, 0, 0, 0, null, "Idle", null));

        public Task<IReadOnlyList<GutenbergCatalogBook>> SearchAsync(
            GutenbergCatalogSearchQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
