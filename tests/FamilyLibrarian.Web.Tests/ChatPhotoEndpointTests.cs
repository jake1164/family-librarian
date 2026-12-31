using System.Net;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Catalog.Discovery;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Application.ModelTesting;
using FamilyLibrarian.Contracts.Conversation;
using FamilyLibrarian.Domain.Catalog;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>PHOTO-ID-1: a photo attached in the web chat, with a question about the book on it, through the real host.</summary>
[TestClass]
public sealed class ChatPhotoEndpointTests
{
    private const string Route = "/api/v1/conversation/photos";
    internal const string LanternReply = "{\"schema\":\"cover-identification/1\",\"legible\":true,\"title\":\"The Lantern Road\",\"author\":\"Mara Quill\"}";

    internal static BookCandidate Lantern() =>
        new("demo", "Demo Source", "seed1", "The Lantern Road", ["Mara Quill"], "A story.", null, null, [],
            [new BookSeriesCandidate("The Lantern Road", "1", true, 1m) { SourceSeriesId = "S1" }])
        {
            AuthorCredits = [new BookAuthorCredit("Mara Quill", null, "A1")],
            SourceKind = ExternalReferenceEntityType.Work
        };

    internal static void Configure(IServiceCollection services, IModelClient model, ScriptedDiscoveryProvider source, bool chat = true)
    {
        services.RemoveAll<IModelClient>();
        services.AddSingleton(model);
        services.RemoveAll<IBookMetadataProvider>();
        services.AddSingleton<IBookMetadataProvider>(source);
        services.RemoveAll<ConversationOptions>();
        services.AddSingleton(new ConversationOptions { Enabled = chat, MatrixEnabled = false, WebEnabled = chat });
    }

    private static async Task<(HttpStatusCode Status, ConversationReplyResponse? Reply)> SendAsync(HttpClient client, byte[] photo, string? text, string? id = null)
    {
        using var response = await client.PostAsJsonAsync(Route, new ConversationPhotoRequest(photo, text, id ?? Guid.NewGuid().ToString("N")));
        return (response.StatusCode, response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<ConversationReplyResponse>() : null);
    }

    [TestMethod]
    public async Task AQuestionAboutThePhotographedBookIsAnsweredFromItsRecordAndNothingIsSaved()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var model = new CoverPhotoEndpointTests.VisionModel(LanternReply);
        var source = new ScriptedDiscoveryProvider(books: [Lantern()]);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services => Configure(services, model, source));
        using var reader = await CoverPhotoEndpointTests.SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);

        Assert.IsFalse((await reader.GetFromJsonAsync<ConversationStatusResponse>("/api/v1/conversation/status"))!.Photos);
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(reader, CoverPhotoEndpointTests.Jpeg(), null)).Status, "Off until an administrator sets it up.");
        await CoverPhotoEndpointTests.EnableVisionAsync(factory);
        Assert.IsTrue((await reader.GetFromJsonAsync<ConversationStatusResponse>("/api/v1/conversation/status"))!.Photos);

        var photo = CoverPhotoEndpointTests.Jpeg(200_000);
        var answer = await SendAsync(reader, photo, "how many books are in this series?", "one");
        Assert.AreEqual(HttpStatusCode.OK, answer.Status);
        Assert.AreEqual("That looks like “The Lantern Road” by Mara Quill.", answer.Reply!.Lead);
        StringAssert.Contains(answer.Reply.Text, "Member One");
        CollectionAssert.AreEqual(photo, model.Requests.Single().Messages[1].Images![0].Bytes);
        Assert.AreEqual(1, source.Calls(DiscoveryOperation.GetBookDetails));

        Assert.IsTrue((await SendAsync(reader, photo, "how many books are in this series?", "one")).Reply!.Replayed);
        Assert.HasCount(1, model.Requests, "A retry of the same message is not read again.");

        var bad = await SendAsync(reader, new byte[500], "list this series");
        Assert.AreEqual(HttpStatusCode.OK, bad.Status);
        Assert.IsEmpty(bad.Reply!.Choices);
        Assert.HasCount(1, model.Requests);

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.AreEqual(0, await database.BookRequests.CountAsync());
        Assert.AreEqual(0, await database.Works.CountAsync(work => work.CanonicalTitle == "The Lantern Road"));
    }

    [TestMethod]
    public async Task APhotoNeedsASignedInMemberATokenTheChatAndASizeWithinTheLimit()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var model = new CoverPhotoEndpointTests.VisionModel(LanternReply);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services => Configure(services, model, new ScriptedDiscoveryProvider(books: [Lantern()])));
        await CoverPhotoEndpointTests.EnableVisionAsync(factory);
        using var anonymous = factory.CreateClient();
        using var withoutToken = await CoverPhotoEndpointTests.SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword, withToken: false);
        using var reader = await CoverPhotoEndpointTests.SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);

        Assert.AreEqual(HttpStatusCode.Unauthorized, (await SendAsync(anonymous, CoverPhotoEndpointTests.Jpeg(), null)).Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(withoutToken, CoverPhotoEndpointTests.Jpeg(), null)).Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(reader, CoverPhotoEndpointTests.Jpeg(), null, new string('x', 101))).Status);
        Assert.IsEmpty((await SendAsync(reader, CoverPhotoEndpointTests.Jpeg(ModelExecutionPolicy.MaxImageBytes + 10), null)).Reply!.Choices, "Just over the photo limit is refused by the engine.");
        Assert.IsEmpty(model.Requests);

        await using var off = new FamilyLibrarianAppFactory(fixture.ConnectionString, services => Configure(services, model, new ScriptedDiscoveryProvider(), chat: false));
        using var offReader = await CoverPhotoEndpointTests.SignInAsync(off, WebTestFixture.UserEmail, WebTestFixture.UserPassword);
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(offReader, CoverPhotoEndpointTests.Jpeg(), null)).Status);
        Assert.IsFalse((await offReader.GetFromJsonAsync<ConversationStatusResponse>("/api/v1/conversation/status"))!.Photos);
        Assert.IsEmpty(model.Requests);
    }

    [TestMethod]
    public async Task ARequestBodyFarOverTheLimitIsRefusedByTheServerItself()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var model = new CoverPhotoEndpointTests.VisionModel(LanternReply);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services => Configure(services, model, new ScriptedDiscoveryProvider()));
        // The in-memory test server has no body size limit; Kestrel applies the endpoint's.
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await CoverPhotoEndpointTests.EnableVisionAsync(factory);
        using var reader = await CoverPhotoEndpointTests.SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);

        HttpStatusCode? status = null;
        try
        {
            status = (await SendAsync(reader, new byte[ModelExecutionPolicy.MaxImageBytes * 2], null)).Status;
        }
        catch (HttpRequestException)
        {
            // Kestrel may close the connection while the body is still being sent.
        }

        Assert.IsTrue(status is null or HttpStatusCode.RequestEntityTooLarge, $"Got {status}.");
        Assert.IsEmpty(model.Requests);
    }
}
