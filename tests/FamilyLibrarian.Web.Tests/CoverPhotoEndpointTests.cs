using System.Net;
using System.Net.Http.Headers;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Application.ModelTesting;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.ModelGateway;
using FamilyLibrarian.Web.Endpoints;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>PHOTO-ID-1: a cover photo sent to the real host becomes a catalog search, and is refused or hidden everywhere it should be.</summary>
[TestClass]
public sealed class CoverPhotoEndpointTests
{
    private const string Route = "/api/v1/catalog/cover-photo/";
    private const string HobbitReply = "{\"schema\":\"cover-identification/1\",\"legible\":true,\"title\":\"The Hobbit\",\"author\":null}";

    internal sealed class VisionModel(string reply) : IModelClient
    {
        public List<ModelRequest> Requests { get; } = [];

        public Task<ModelResponse> CompleteAsync(ModelConnection connection, ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new ModelResponse(true, ModelFailureKind.None, null, reply, [], "stop", "test/vision", new(10, 10, 20), 1));
        }
    }

    private static FamilyLibrarianAppFactory Factory(WebTestFixture fixture, IModelClient model) => new(fixture.ConnectionString, services =>
    {
        services.RemoveAll<IModelClient>();
        services.AddSingleton(model);
    });

    internal static async Task<HttpClient> SignInAsync(FamilyLibrarianAppFactory factory, string email, string password, bool withToken = true)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = password });
        Assert.AreEqual(HttpStatusCode.NoContent, login.StatusCode);
        if (withToken)
        {
            client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        }

        return client;
    }

    internal static async Task EnableVisionAsync(FamilyLibrarianAppFactory factory)
    {
        using var admin = await SignInAsync(factory, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        using var save = await admin.PutAsJsonAsync("/api/v1/admin/model-gateway/", new SaveModelGatewaySettingsRequest("http://example.test", false,
            [new("VisionCoverIdentification", true, "Local", "test/vision", null)]));
        Assert.AreEqual(HttpStatusCode.OK, save.StatusCode, await save.Content.ReadAsStringAsync());
        using var enable = await admin.PutAsJsonAsync("/api/v1/admin/model-gateway/enabled", new SetModelGatewayEnabledRequest(true));
        Assert.AreEqual(HttpStatusCode.OK, enable.StatusCode);
    }

    /// <summary>A JPEG with empty pixel data: the host never decodes pixels.</summary>
    internal static byte[] Jpeg(int total = 300)
    {
        byte[] head =
        [
            0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x04, 0xB0, 0x03, 0x20, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1,
            0xFF, 0xDA, 0x00, 0x0C, 3, 1, 0, 2, 0x11, 3, 0x11, 0, 0x3F, 0
        ];
        return [.. head, .. new byte[total - head.Length - 2], 0xFF, 0xD9];
    }

    private static async Task<(HttpStatusCode Status, CoverPhotoResponse? Body)> SendAsync(HttpClient client, byte[] bytes, string type = "image/jpeg")
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        using var response = await client.PostAsync(Route, content);
        var hasBody = response.StatusCode is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable ||
            (response.StatusCode == HttpStatusCode.BadRequest && response.Content.Headers.ContentType?.MediaType == "application/json");
        return (response.StatusCode, hasBody ? await response.Content.ReadFromJsonAsync<CoverPhotoResponse>() : null);
    }

    [TestMethod]
    public async Task AMembersPhotoBecomesASearchAndBadUploadsNeverReachTheModel()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var model = new VisionModel(HobbitReply);
        await using var factory = Factory(fixture, model);
        using var reader = await SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);

        Assert.IsFalse((await reader.GetFromJsonAsync<CoverPhotoStatusResponse>(Route))!.Available, "Off until an administrator sets it up.");
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(reader, Jpeg())).Status);

        await EnableVisionAsync(factory);

        Assert.IsTrue((await reader.GetFromJsonAsync<CoverPhotoStatusResponse>(Route))!.Available);
        var notAPicture = await SendAsync(reader, new byte[500]);
        var wrongLabel = await SendAsync(reader, Jpeg(), "image/png");
        var tooLarge = await SendAsync(reader, Jpeg(ModelExecutionPolicy.MaxImageBytes + 50_000));
        Assert.AreEqual(HttpStatusCode.BadRequest, notAPicture.Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, wrongLabel.Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, tooLarge.Status);
        StringAssert.Contains(tooLarge.Body!.Message, "4 MB");
        Assert.IsEmpty(model.Requests);

        // Over 64 KB, where a form upload would have been written to a temporary file.
        var photo = Jpeg(200_000);
        var found = await SendAsync(reader, photo);
        Assert.AreEqual(HttpStatusCode.OK, found.Status);
        Assert.AreEqual("The Hobbit", found.Body!.Query);
        CollectionAssert.AreEqual(photo, model.Requests.Single().Messages[1].Images![0].Bytes);
    }

    [TestMethod]
    public async Task APhotoNeedsASignedInMemberAnAntiforgeryTokenAndStaysWithinTheRateLimit()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var model = new VisionModel(HobbitReply);
        await using var factory = Factory(fixture, model);
        await EnableVisionAsync(factory);
        using var anonymous = factory.CreateClient();
        using var withoutToken = await SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword, withToken: false);
        using var admin = await SignInAsync(factory, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);

        Assert.AreEqual(HttpStatusCode.Unauthorized, (await SendAsync(anonymous, Jpeg())).Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(withoutToken, Jpeg())).Status);
        Assert.IsEmpty(model.Requests);

        // Two windows' worth plus one: the limit must show even if the minute rolls over during the loop.
        var statuses = new List<HttpStatusCode>();
        for (var index = 0; index <= CoverPhotoEndpoints.PhotosPerMinute * 2; index++)
        {
            statuses.Add((await SendAsync(admin, new byte[10])).Status);
        }

        Assert.AreEqual(HttpStatusCode.BadRequest, statuses[0]);
        CollectionAssert.Contains(statuses, HttpStatusCode.TooManyRequests);
    }

    [TestMethod]
    public async Task AnUnusableModelReplyIsReportedAsUnavailable()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var factory = Factory(fixture, new VisionModel("It is The Hobbit."));
        await EnableVisionAsync(factory);
        using var reader = await SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);

        var answer = await SendAsync(reader, Jpeg());

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, answer.Status);
        Assert.IsNull(answer.Body!.Query);
        Assert.IsNotNull(answer.Body.Message);
    }
}
