using System.Net;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Providers;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

/// <summary>
/// The real HTTP client against the withdrawal contract: <c>POST /acquire/withdraw</c> with the original key and no body,
/// where only a 204 or a 200 naming a job is an answer. Everything else, including a truncated or misshapen body, is
/// inconclusive and must reach the caller as an exception it can treat as "keep the hold and retry".
/// </summary>
[TestClass]
public sealed class ExternalProviderWithdrawalClientTests
{
    private const string BaseUrl = "http://provider.test";

    private static (ExternalProviderClient Client, RecordingHandler Handler) Create(
        Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new RecordingHandler(respond);
        return (new ExternalProviderClient(new HandlerFactory(handler)), handler);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    [TestMethod]
    public async Task WithdrawalPostsTheOriginalKeyWithNoBodyAndTheApiKey()
    {
        var (client, handler) = Create(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var answer = await client.WithdrawAcquireAsync(BaseUrl, "secret", "original-key", CancellationToken.None);

        Assert.IsTrue(answer.KeyClosed);
        Assert.IsNull(answer.JobId);
        var request = handler.Single();
        Assert.AreEqual(HttpMethod.Post, request.Method);
        Assert.AreEqual("/acquire/withdraw", request.Uri.AbsolutePath);
        Assert.AreEqual("original-key", request.Headers["Idempotency-Key"].Single());
        Assert.IsFalse(request.HadBody, "The withdrawal carries no body.");
        Assert.IsTrue(request.Headers.ContainsKey("Authorization") || request.Headers.ContainsKey("X-Api-Key"),
            "The provider's credential is sent as for every other call.");
    }

    [TestMethod]
    public async Task A200NamingAJobIsReturnedForTheCallerToCancelAndReconcile()
    {
        var (client, _) = Create(_ => Json(HttpStatusCode.OK, """{"jobId":"job-42"}"""));

        var answer = await client.WithdrawAcquireAsync(BaseUrl, null, "k", CancellationToken.None);

        Assert.IsFalse(answer.KeyClosed);
        Assert.AreEqual("job-42", answer.JobId);
    }

    [TestMethod]
    [DataRow("""{"jobId":"job-4""")]
    [DataRow("")]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("\"job-1\"")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("""{"jobId":null}""")]
    [DataRow("""{"jobId":"  "}""")]
    [DataRow("""{"jobId":{"nested":true}}""")]
    [DataRow("""{"jobId":["a"]}""")]
    public async Task ATruncatedOrMisshapenSuccessBodyIsAnUnreadableAnswerNotAConclusion(string body)
    {
        var (client, _) = Create(_ => Json(HttpStatusCode.OK, body));

        await Assert.ThrowsExactlyAsync<ExternalProviderProtocolException>(() =>
            client.WithdrawAcquireAsync(BaseUrl, null, "k", CancellationToken.None));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.Conflict)]
    [DataRow(HttpStatusCode.Accepted)]
    [DataRow(HttpStatusCode.BadRequest)]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.InternalServerError)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task AnyOtherStatusConcludesNothing(HttpStatusCode status)
    {
        var (client, _) = Create(_ => Json(status, """{"jobId":"job-1"}"""));

        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            client.WithdrawAcquireAsync(BaseUrl, null, "k", CancellationToken.None));
        Assert.AreEqual(status, failure.StatusCode);
    }

    [TestMethod]
    public async Task AnUnreachableSourceSurfacesAsATransportFailure()
    {
        var (client, _) = Create(_ => throw new HttpRequestException("connection refused"));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            client.WithdrawAcquireAsync(BaseUrl, null, "k", CancellationToken.None));
    }

    [TestMethod]
    public async Task CallerCancellationPropagatesAndIsNeverWrappedAsAnUnreadableAnswer()
    {
        using var cancellation = new CancellationTokenSource();
        var (client, _) = Create(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        var failure = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            client.WithdrawAcquireAsync(BaseUrl, null, "k", cancellation.Token));
        Assert.IsNotInstanceOfType<ExternalProviderProtocolException>(failure);
    }

    // ---- the opt-in is announced on the original request and its normal retries, and only when negotiated ----------------------------

    [TestMethod]
    public async Task AnOptedInSubmissionAnnouncesTheFeatureOnTheOriginalRequestAndEveryRetry()
    {
        var (client, handler) = Create(_ => Json(HttpStatusCode.Accepted, """{"jobId":"job-1","state":"queued"}"""));
        var request = new ExternalAcquireRequest(Guid.NewGuid(), "candidate", null, null, RequestMediaType.Ebook, AcquireWithdrawal: true);

        await client.SubmitAcquireAsync(BaseUrl, null, request, "the-key", CancellationToken.None);
        await client.SubmitAcquireAsync(BaseUrl, null, request, "the-key", CancellationToken.None);

        Assert.AreEqual(2, handler.Requests.Count);
        foreach (var sent in handler.Requests)
        {
            Assert.AreEqual("/acquire", sent.Uri.AbsolutePath);
            Assert.AreEqual("acquire-withdrawal", sent.Headers["Family-Librarian-Features"].Single());
            Assert.AreEqual("the-key", sent.Headers["Idempotency-Key"].Single());
        }
    }

    [TestMethod]
    public async Task ASubmissionThatDidNotNegotiateTheFeatureSendsNoAnnouncement()
    {
        var (client, handler) = Create(_ => Json(HttpStatusCode.Accepted, """{"jobId":"job-1","state":"queued"}"""));
        var request = new ExternalAcquireRequest(Guid.NewGuid(), "candidate", null, null, RequestMediaType.Ebook);

        await client.SubmitAcquireAsync(BaseUrl, null, request, "the-key", CancellationToken.None);

        Assert.IsFalse(handler.Single().Headers.ContainsKey("Family-Librarian-Features"));
    }

    private sealed record Sent(HttpMethod Method, Uri Uri, Dictionary<string, string[]> Headers, bool HadBody);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        public Sent Single() => Requests.Single();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
            if (request.Content is not null)
            {
                foreach (var pair in request.Content.Headers)
                {
                    headers[pair.Key] = pair.Value.ToArray();
                }
            }

            Requests.Add(new Sent(request.Method, request.RequestUri!, headers, request.Content is not null));
            try
            {
                return Task.FromResult(respond(request));
            }
            catch (Exception exception)
            {
                return Task.FromException<HttpResponseMessage>(exception);
            }
        }
    }

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
