using System.Net;
using System.Text;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.ModelGateway;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class ModelGatewayApiClientTests
{
    [TestMethod]
    public async Task TheConnectionProbeSendsTheAntiforgeryToken()
    {
        var handler = new RecordingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://host.test/") };
        var client = new ModelGatewayApiClient(http, new AntiforgeryTokenProvider(http));

        await client.ProbeConnectionAsync("http://model.test", null);

        // The host refuses the probe without it, which showed as "The connection could not be tested".
        Assert.AreEqual("token-value", handler.ProbeToken);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string? ProbeToken { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isProbe = request.Method == HttpMethod.Post;
            if (isProbe && request.Headers.TryGetValues(AntiforgeryTokenProvider.HeaderName, out var values))
            {
                ProbeToken = values.Single();
            }

            var body = isProbe
                ? "{\"reached\":true,\"models\":[],\"problem\":null,\"endpointTested\":null,\"keySource\":\"none\"}"
                : "{\"token\":\"token-value\",\"requestToken\":\"token-value\"}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
