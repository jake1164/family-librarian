using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.ModelTesting;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.ModelGateway;
using FamilyLibrarian.Infrastructure.Communications;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// PHOTO-ID-1: a photo sent to the bot, from the homeserver's JSON through the real Matrix client, router, conversation engine and
/// database. Only the homeserver and the model are scripted.
/// </summary>
[TestClass]
public sealed class MatrixPhotoHostTests
{
    private const string HobbitReply = "{\"schema\":\"cover-identification/1\",\"legible\":true,\"title\":\"The Hobbit\",\"author\":null}";
    private const string PrivateDetail = "51.5007N-0.1246W";

    private sealed class VisionModel : IModelClient
    {
        public List<ModelRequest> Requests { get; } = [];

        public Task<ModelResponse> CompleteAsync(ModelConnection connection, ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new ModelResponse(true, ModelFailureKind.None, null, HobbitReply, [], "stop", "test/vision", new(10, 10, 20), 1));
        }
    }

    private sealed class Homeserver : HttpMessageHandler, IHttpClientFactory
    {
        private JsonArray events = [];
        private string room = "";
        private int batch;

        public byte[]? Photo { get; set; }

        public List<string> Downloads { get; } = [];

        public List<string> Sent { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        public void Deliver(ConversationHostTests.LinkedUser user, string id, JsonObject content, string? sender = null)
        {
            room = user.Room;
            events = [new JsonObject { ["type"] = "m.room.message", ["sender"] = sender ?? user.MatrixId, ["event_id"] = id, ["content"] = content }];
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/media/", StringComparison.Ordinal))
            {
                Downloads.Add(path);
                return Photo is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Photo) };
            }

            if (path.EndsWith("/sync", StringComparison.Ordinal))
            {
                var body = new JsonObject
                {
                    ["next_batch"] = $"b{++batch}",
                    ["rooms"] = new JsonObject { ["join"] = new JsonObject { [room] = new JsonObject { ["timeline"] = new JsonObject { ["events"] = events } } } }
                };
                events = [];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString()) };
            }

            if (path.Contains("/send/", StringComparison.Ordinal))
            {
                using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Sent.Add(sent.RootElement.GetProperty("body").GetString()!);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private static JsonObject PhotoMessage(string? written = null) => new()
    {
        ["msgtype"] = "m.image", ["filename"] = "IMG_1.jpg", ["body"] = written ?? "IMG_1.jpg", ["url"] = "mxc://matrix.example.test/photo1"
    };

    private static JsonObject TextMessage(string text) => new() { ["msgtype"] = "m.text", ["body"] = text };

    /// <summary>A photo with an Exif block where a camera writes the place it was taken.</summary>
    private static byte[] PhotoWithLocation()
    {
        var jpeg = CoverPhotoEndpointTests.Jpeg(5_000);
        var detail = Encoding.ASCII.GetBytes("Exif\0\0" + PrivateDetail);
        return [.. jpeg[..2], 0xFF, 0xE1, 0, (byte)(detail.Length + 2), .. detail, .. jpeg[2..]];
    }

    private static async Task<FamilyLibrarianAppFactory> CreateAsync(WebTestFixture fixture, Homeserver homeserver, VisionModel model, bool vision = true)
    {
        var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<ConversationOptions>();
            services.AddSingleton(new ConversationOptions { Enabled = true, MatrixEnabled = true });
            services.RemoveAll<IModelClient>();
            services.AddSingleton<IModelClient>(model);
            services.RemoveAll<IMatrixClient>();
            services.AddSingleton<IMatrixClient>(new HttpMatrixClient(homeserver));
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
        var now = DateTimeOffset.UtcNow;
        var matrix = new MatrixSettings(now);
        matrix.SetSettings("https://matrix.example.test", "@bot:example.test", actorUserId: null, now);
        matrix.SetAccessToken(protector.Protect(CommunicationSecretPurposes.MatrixAccessToken, "test-access-token"), protector.FormatVersion, actorUserId: null, now);
        matrix.SetEnabled(true, actorUserId: null, now);
        database.Add(matrix);
        var gateway = new ModelGatewaySettings(now);
        gateway.Configure("http://models.example.test", false, null, now);
        gateway.ConfigureRole(ModelRole.VisionCoverIdentification, vision, ModelPlacement.Local, "test/vision", null, null, now);
        gateway.SetEnabled(true, null, now);
        database.Add(gateway);
        await database.SaveChangesAsync();
        return factory;
    }

    private static async Task PollAsync(FamilyLibrarianAppFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MatrixInboundSyncCoordinator>().PollOnceAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task APhotoBecomesTheUsualNumberedListAndAReplayIsNotReadOrAnsweredTwice()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (homeserver, model) = (new Homeserver { Photo = PhotoWithLocation() }, new VisionModel());
        await using var factory = await CreateAsync(fixture, homeserver, model);
        var user = await ConversationHostTests.CreateLinkedUserAsync(factory);

        homeserver.Deliver(user, "$p1", PhotoMessage());
        await PollAsync(factory);

        StringAssert.StartsWith(homeserver.Sent.Single(), "I read “The Hobbit” on that cover and found this:\n1. The Hobbit");
        var seen = model.Requests.Single().Messages[1].Images!.Single().Bytes;
        Assert.IsFalse(Encoding.Latin1.GetString(seen).Contains(PrivateDetail, StringComparison.Ordinal), "Where it was taken never reaches the model.");
        CollectionAssert.AreEqual(CoverPhotoEndpointTests.Jpeg(5_000), seen);

        homeserver.Deliver(user, "$p1", PhotoMessage());
        await PollAsync(factory);
        Assert.HasCount(1, homeserver.Sent);
        Assert.HasCount(1, model.Requests);
        Assert.HasCount(1, homeserver.Downloads);

        homeserver.Deliver(user, "$t1", TextMessage("request 1 ebook"));
        await PollAsync(factory);
        StringAssert.Contains(homeserver.Sent[^1], "Requested “The Hobbit");
    }

    [TestMethod]
    public async Task APhotoThatCannotBeUsedSaysSoAndKeepsTheCurrentList()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (homeserver, model) = (new Homeserver(), new VisionModel());
        await using var factory = await CreateAsync(fixture, homeserver, model);
        var user = await ConversationHostTests.CreateLinkedUserAsync(factory);
        homeserver.Deliver(user, "$t1", TextMessage("Find The Hobbit"));
        await PollAsync(factory);

        homeserver.Deliver(user, "$p1", PhotoMessage());
        await PollAsync(factory);
        StringAssert.Contains(homeserver.Sent[^1], "couldn't open that photo");

        homeserver.Photo = Encoding.ASCII.GetBytes("GIF89a" + new string('x', 400));
        homeserver.Deliver(user, "$p2", PhotoMessage());
        await PollAsync(factory);
        StringAssert.Contains(homeserver.Sent[^1], "Only PNG, JPEG and WebP");
        Assert.IsEmpty(model.Requests);

        homeserver.Deliver(user, "$t2", TextMessage("1"));
        await PollAsync(factory);
        StringAssert.Contains(homeserver.Sent[^1], "Which format");

        homeserver.Photo = PhotoWithLocation();
        homeserver.Deliver(user, "$p3", PhotoMessage("request it"));
        await PollAsync(factory);
        StringAssert.Contains(homeserver.Sent[^1], "Reply with a number to request it");
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<AppDbContext>().BookRequests.CountAsync(), "What is written on a photo never requests by itself.");
    }

    [TestMethod]
    public async Task WithoutAModelOrFromAnotherSenderAPhotoIsNeverFetched()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (homeserver, model) = (new Homeserver { Photo = PhotoWithLocation() }, new VisionModel());
        await using var factory = await CreateAsync(fixture, homeserver, model, vision: false);
        var user = await ConversationHostTests.CreateLinkedUserAsync(factory);

        homeserver.Deliver(user, "$p1", PhotoMessage(), sender: "@intruder:example.test");
        await PollAsync(factory);
        Assert.IsEmpty(homeserver.Sent);

        homeserver.Deliver(user, "$p2", PhotoMessage());
        await PollAsync(factory);

        StringAssert.StartsWith(homeserver.Sent.Single(), "I can't read photos. Tell me the title");
        Assert.IsEmpty(homeserver.Downloads);
        Assert.IsEmpty(model.Requests);
    }
}
