using System.Net;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Infrastructure.Communications;

namespace FamilyLibrarian.Infrastructure.Tests.Communications;

[TestClass]
public sealed class HttpMatrixClientTests
{
    [TestMethod]
    [DataRow("{\"event_id\":\"$sent-question\"}", "$sent-question")]
    [DataRow("{}", null)]
    [DataRow("", null)]
    [DataRow("{\"event_id\":12}", null)]
    public async Task PlainMessageReturnsTheHomeserverEventWithoutChangingSendSuccess(string json, string? expectedId)
    {
        var result = await CreateClient(new RecordingHandler(HttpStatusCode.OK, json)).SendMessageAsync(
            CreateSettings(), "token", "!room:example.test", "question", CancellationToken.None);
        Assert.IsTrue(result.Succeeded);
        var property = result.GetType().GetProperty("EventId");
        Assert.IsNotNull(property, "Plain Matrix send results must carry the homeserver event id additively.");
        Assert.AreEqual(expectedId, property.GetValue(result));
    }

    private static readonly DateTimeOffset Now = new(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task SendRichMessageAsyncSendsTheDocumentedHtmlPayloadAndParsesTheEventId()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"event_id": "$abc123"}""");
        var client = CreateClient(handler);

        var result = await client.SendRichMessageAsync(
            CreateSettings(), "token", "!room:example.test", "plain body", "<b>html body</b>", CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("$abc123", result.EventId);

        var payload = handler.RequestPayload!;
        Assert.AreEqual("m.text", payload["msgtype"]!.GetValue<string>());
        Assert.AreEqual("plain body", payload["body"]!.GetValue<string>());
        Assert.AreEqual("org.matrix.custom.html", payload["format"]!.GetValue<string>());
        Assert.AreEqual("<b>html body</b>", payload["formatted_body"]!.GetValue<string>());
        var expectedRoomSegment = Uri.EscapeDataString("!room:example.test");
        StringAssert.Contains(handler.RequestUri!.AbsolutePath, $"/rooms/{expectedRoomSegment}/send/m.room.message/");
    }

    [TestMethod]
    public async Task SendRichMessageAsyncFailureDoesNotLeakTheRequestBodyIntoTheErrorMessage()
    {
        var handler = new RecordingHandler(HttpStatusCode.Forbidden, """{"errcode": "M_FORBIDDEN", "error": "no"}""");
        var client = CreateClient(handler);

        var result = await client.SendRichMessageAsync(
            CreateSettings(), "token", "!room:example.test", "plain body with a secret link", "html",
            CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        Assert.IsNull(result.EventId);
        StringAssert.Contains(result.Error, "M_FORBIDDEN");
        StringAssert.DoesNotMatch(
            result.Error!, new System.Text.RegularExpressions.Regex("secret link"));
    }

    [TestMethod]
    public async Task EditMessageAsyncSendsTheDocumentedMReplacePayload()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"event_id": "$edit1"}""");
        var client = CreateClient(handler);

        var result = await client.EditMessageAsync(
            CreateSettings(), "token", "!room:example.test", "$original", "new plain", "<i>new html</i>",
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);

        var payload = handler.RequestPayload!;
        Assert.AreEqual("* new plain", payload["body"]!.GetValue<string>());
        Assert.AreEqual("* <i>new html</i>", payload["formatted_body"]!.GetValue<string>());
        Assert.AreEqual("org.matrix.custom.html", payload["format"]!.GetValue<string>());

        var newContent = payload["m.new_content"]!.AsObject();
        Assert.AreEqual("new plain", newContent["body"]!.GetValue<string>());
        Assert.AreEqual("<i>new html</i>", newContent["formatted_body"]!.GetValue<string>());
        Assert.AreEqual("m.text", newContent["msgtype"]!.GetValue<string>());

        var relatesTo = payload["m.relates_to"]!.AsObject();
        Assert.AreEqual("m.replace", relatesTo["rel_type"]!.GetValue<string>());
        Assert.AreEqual("$original", relatesTo["event_id"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task EditMessageAsyncFailurePathReturnsTheHomeserverError()
    {
        var handler = new RecordingHandler(HttpStatusCode.NotFound, """{"errcode": "M_NOT_FOUND", "error": "unknown room"}""");
        var client = CreateClient(handler);

        var result = await client.EditMessageAsync(
            CreateSettings(), "token", "!room:example.test", "$original", "plain", "html", CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Error, "M_NOT_FOUND");
    }

    private static async Task<IReadOnlyList<MatrixInboundMessage>> SyncAsync(params string[] events)
    {
        var body = "{\"next_batch\":\"n1\",\"rooms\":{\"join\":{\"!r:example.test\":{\"timeline\":{\"events\":[" + string.Join(",", events) + "]}}}}}";
        var result = await CreateClient(new RecordingHandler(HttpStatusCode.OK, body)).SyncAsync(CreateSettings(), "token", "s", CancellationToken.None);
        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual("n1", result.NextBatch);
        return result.Messages;
    }

    private static string Event(string content, string id = "$e", string type = "m.room.message", string sender = "\"@reader:example.test\"") =>
        $"{{\"type\":\"{type}\",\"sender\":{sender},\"event_id\":\"{id}\",\"content\":{content}}}";

    [TestMethod]
    public async Task SyncReadsPhotosWithWhatWasWrittenAndSkipsEditsOfThem()
    {
        var messages = await SyncAsync(
            Event("""{"msgtype":"m.image","body":"IMG_1.jpg","url":"mxc://example.test/one"}"""),
            Event("""{"msgtype":"m.image","body":"IMG_1.jpg","filename":"IMG_1.jpg","url":"mxc://example.test/two"}"""),
            Event("""{"msgtype":"m.image","body":"is this in a series?","filename":"IMG_1.jpg","url":"mxc://example.test/three"}"""),
            Event("""{"msgtype":"m.image","body":"a.jpg","url":"mxc://example.test/../../secret"}"""),
            Event("""{"msgtype":"m.image","body":"a.jpg","file":{"url":"mxc://example.test/enc"}}"""),
            Event("""{"msgtype":"m.image","body":"* new","filename":"a.jpg","url":"mxc://example.test/one","m.relates_to":{"rel_type":"m.replace","event_id":"$e"}}"""));

        Assert.HasCount(5, messages);
        Assert.AreEqual("one", messages[0].Image!.Uri!.MediaId);
        Assert.AreEqual("example.test", messages[0].Image!.Uri!.ServerName);
        Assert.AreEqual(string.Empty, messages[0].Body, "A file name is not something the person wrote.");
        Assert.AreEqual(string.Empty, messages[1].Body);
        Assert.AreEqual("is this in a series?", messages[2].Body);
        Assert.IsNotNull(messages[3].Image);
        Assert.IsNull(messages[3].Image!.Uri);
        Assert.IsTrue(messages[4].IsEncrypted);
    }

    [TestMethod]
    public async Task AMalformedEventNeverStopsTheMessagesAfterIt()
    {
        var messages = await SyncAsync(
            "null", "7", "\"text\"",
            Event("7"), Event("{\"msgtype\":\"m.text\",\"body\":7}"), Event("{\"msgtype\":[],\"body\":\"x\"}"),
            Event("{\"msgtype\":\"m.text\",\"body\":\"x\"}", sender: "{}"),
            Event("{\"msgtype\":\"m.image\",\"body\":\"x\",\"url\":{}}"),
            Event("{\"msgtype\":\"m.text\",\"body\":\"first\",\"m.relates_to\":\"odd\"}"),
            Event("{\"msgtype\":\"m.text\",\"body\":\"second\",\"m.relates_to\":{\"m.in_reply_to\":{\"event_id\":\"$q\"}}}"),
            Event("{\"msgtype\":\"m.text\",\"body\":\"own\"}", sender: "\"@bot:example.test\""),
            Event("{}", type: "m.room.encrypted"));

        Assert.HasCount(4, messages);
        Assert.IsNull(messages[0].Image!.Uri);
        Assert.AreEqual("first", messages[1].Body);
        Assert.AreEqual("second", messages[2].Body);
        Assert.AreEqual("$q", messages[2].ReplyToEventId);
        Assert.IsTrue(messages[3].IsEncrypted);
    }

    [TestMethod]
    public async Task APhotoIsFetchedThroughTheAuthenticatedMediaApiAndReadingStopsAtTheLimit()
    {
        var uri = MatrixMediaUri.TryParse("mxc://[::1]:8448/a_b-1")!;
        var handler = new RecordingHandler(HttpStatusCode.OK, new string('x', ModelExecutionPolicy.MaxImageBytes + 500));
        var client = CreateClient(handler);

        var scaled = await client.DownloadImageAsync(CreateSettings(), "token", uri, scaled: true, CancellationToken.None);

        Assert.HasCount(ModelExecutionPolicy.MaxImageBytes + 1, scaled!);
        Assert.AreEqual("Bearer token", handler.Authorization);
        StringAssert.StartsWith(handler.RequestUri!.PathAndQuery, "/_matrix/client/v1/media/thumbnail/%5B%3A%3A1%5D%3A8448/a_b-1?width=1600&height=1600&method=scale");

        await client.DownloadImageAsync(CreateSettings(), "token", uri, scaled: false, CancellationToken.None);
        Assert.AreEqual("/_matrix/client/v1/media/download/%5B%3A%3A1%5D%3A8448/a_b-1", handler.RequestUri!.PathAndQuery);

        Assert.IsNull(await CreateClient(new RecordingHandler(HttpStatusCode.NotFound, "{}"))
            .DownloadImageAsync(CreateSettings(), "token", uri, scaled: true, CancellationToken.None));
    }

    private static HttpMatrixClient CreateClient(HttpMessageHandler handler) =>
        new(new TestHttpClientFactory(handler));

    private static MatrixSettings CreateSettings()
    {
        var settings = new MatrixSettings(Now);
        settings.SetSettings("https://matrix.example.test", "@bot:example.test", null, Now);
        return settings;
    }

    private sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class RecordingHandler(HttpStatusCode statusCode, string responseBody) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        public JsonObject? RequestPayload { get; private set; }

        public string? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            if (request.Content is not null)
            {
                var body = await request.Content.ReadAsStringAsync(cancellationToken);
                RequestPayload = JsonNode.Parse(body) as JsonObject;
            }

            return new HttpResponseMessage(statusCode) { Content = new StringContent(responseBody) };
        }
    }
}
