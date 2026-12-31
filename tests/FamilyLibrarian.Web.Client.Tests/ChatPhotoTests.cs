using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Catalog;
using FamilyLibrarian.Web.Client.Conversation;
using FamilyLibrarian.Web.Client.Pages;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>PHOTO-ID-1: attaching a photo of a book to a chat message.</summary>
[TestClass]
public sealed class ChatPhotoTests
{
    private const string Answer =
        "{\"kind\":\"Answer\",\"text\":\"That looks like it.\",\"choices\":[],\"requests\":[],\"suggestedReplies\":[],\"requestId\":null,\"replayed\":false," +
        "\"answers\":[{\"kind\":\"answer\",\"heading\":\"The books:\",\"lines\":[],\"groups\":[],\"notes\":[],\"href\":null}],\"lead\":\"That looks like it.\"}";

    private sealed class Host(bool photos, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Posts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add((path, await request.Content!.ReadAsStringAsync(cancellationToken)));
                return status == HttpStatusCode.OK ? Json(status, Answer) : new HttpResponseMessage(status);
            }

            return Json(HttpStatusCode.OK, path.EndsWith("/status", StringComparison.Ordinal)
                ? $"{{\"enabled\":true,\"maxMessageLength\":500,\"photos\":{(photos ? "true" : "false")}}}"
                : "{\"token\":\"t\",\"requestToken\":\"t\",\"headerName\":\"X-T\"}");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
            new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static BunitContext Context(Host host, bool admin = false, Func<IBrowserFile, Task<IBrowserFile>>? shrink = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var user = context.AddAuthorization().SetAuthorized("someone");
        if (admin) user.SetRoles("Admin");
        var http = new HttpClient(host) { BaseAddress = new Uri("http://localhost/") };
        var tokens = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new CoverPhotoApiClient(http, tokens, shrink ?? Task.FromResult));
        context.Services.AddSingleton(new ConversationApiClient(http, tokens));
        return context;
    }

    private static void Attach(IRenderedComponent<Chat> chat)
    {
        chat.WaitForElement(".chat-photo-button");
        chat.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary([1, 2, 3], "cover.jpg", contentType: "image/jpeg"));
    }

    [TestMethod]
    public async Task AnAttachedPhotoIsSentWithItsQuestionOnlyWhenTheReaderSendsIt()
    {
        var host = new Host(photos: true);
        await using var context = Context(host);
        var chat = context.Render<Chat>();

        Attach(chat);
        chat.WaitForElement(".chat-photo-attached");
        Assert.IsEmpty(host.Posts);
        chat.Find("input[aria-label='Message to the librarian']").Input("list this series");
        chat.Find("form").Submit();

        chat.WaitForAssertion(() => StringAssert.Contains(chat.Markup, "That looks like it."));
        var (path, body) = host.Posts.Single();
        Assert.AreEqual("/api/v1/conversation/photos", path);
        using var json = JsonDocument.Parse(body);
        Assert.AreEqual("list this series", json.RootElement.GetProperty("text").GetString());
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, json.RootElement.GetProperty("photo").GetBytesFromBase64());
        Assert.IsEmpty(chat.FindAll(".chat-photo-attached"), "The next message does not carry the photo again.");
    }

    [TestMethod]
    public async Task APhotoCanBeSentAloneOrRemoved()
    {
        var host = new Host(photos: true);
        await using var context = Context(host);
        var chat = context.Render<Chat>();

        Attach(chat);
        chat.WaitForElement(".chat-photo-attached button").Click();
        chat.WaitForAssertion(() => Assert.IsEmpty(chat.FindAll(".chat-photo-attached")));
        chat.Find("form").Submit();
        Assert.IsEmpty(host.Posts);

        Attach(chat);
        chat.WaitForElement(".chat-photo-attached");
        chat.Find("form").Submit();
        chat.WaitForAssertion(() => Assert.HasCount(1, host.Posts));
    }

    [TestMethod]
    public async Task APictureTheBrowserCannotOpenSaysSoAndIsNotAttached()
    {
        await using var context = Context(new Host(photos: true), shrink: _ => throw new IOException("cannot decode"));
        var chat = context.Render<Chat>();

        Attach(chat);

        chat.WaitForAssertion(() => StringAssert.Contains(chat.Find(".chat-photo-message").TextContent, "couldn't open"));
        Assert.IsEmpty(chat.FindAll(".chat-photo-attached"));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests, "at once")]
    [DataRow(HttpStatusCode.NotFound, "available right now")]
    [DataRow(HttpStatusCode.InternalServerError, "couldn't reach")]
    public async Task ARefusedPhotoGetsAnAnswerInTheConversation(HttpStatusCode status, string expected)
    {
        await using var context = Context(new Host(photos: true, status));
        var chat = context.Render<Chat>();

        Attach(chat);
        chat.WaitForElement(".chat-photo-attached");
        chat.Find("form").Submit();

        chat.WaitForAssertion(() => StringAssert.Contains(System.Net.WebUtility.HtmlDecode(chat.Markup), expected));
    }

    [TestMethod]
    public async Task WhenItIsNotSetUpMembersSeeNothingAndAdministratorsSeeWhereToTurnItOn()
    {
        await using var member = Context(new Host(photos: false));
        await using var admin = Context(new Host(photos: false), admin: true);

        var hidden = member.Render<Chat>();
        var pointer = admin.Render<Chat>();

        pointer.WaitForAssertion(() => Assert.AreEqual("admin/model-gateway", pointer.Find(".chat-photo-setup a").GetAttribute("href")));
        hidden.WaitForElement("form");
        Assert.IsEmpty(hidden.FindAll(".chat-photo-button"));
        Assert.IsEmpty(hidden.FindAll(".chat-photo-setup"));
    }
}
