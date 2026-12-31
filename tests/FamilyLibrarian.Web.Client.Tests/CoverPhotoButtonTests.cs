using System.Net;
using System.Text;
using Bunit;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Catalog;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class CoverPhotoButtonTests
{
    private sealed class Host(bool available, HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public List<string?> PostedTypes { get; } = [];

        public TaskCompletionSource? Hold { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                PostedTypes.Add(request.Content!.Headers.ContentType?.MediaType);
                if (Hold is not null) await Hold.Task.WaitAsync(cancellationToken);
                return Json(status, answer);
            }

            return request.RequestUri!.AbsolutePath.Contains("cover-photo", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, available ? "{\"available\":true}" : "{\"available\":false}")
                : Json(HttpStatusCode.OK, "{\"token\":\"t\",\"requestToken\":\"t\",\"headerName\":\"X-T\"}");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
            new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class Photo : IBrowserFile
    {
        public string Name => "cover.jpg";

        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

        public long Size => 3;

        public string ContentType => "image/jpeg";

        public Stream OpenReadStream(long maxAllowedSize = 512_000, CancellationToken cancellationToken = default) => new MemoryStream([1, 2, 3]);
    }

    private static BunitContext Context(Host host, bool admin = false, Func<IBrowserFile, Task<IBrowserFile>>? shrink = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var user = context.AddAuthorization().SetAuthorized("someone");
        if (admin) user.SetRoles("Admin");
        var http = new HttpClient(host) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new CoverPhotoApiClient(http, new AntiforgeryTokenProvider(http), shrink ?? Task.FromResult));
        return context;
    }

    private static void Choose(IRenderedComponent<CoverPhotoButton> button) =>
        button.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary([1, 2, 3], "cover.jpg", contentType: "image/jpeg"));

    /// <summary>UploadFiles blocks until everything the choice sets off has ended; this leaves it running.</summary>
    private static Task StartChoosing(IRenderedComponent<CoverPhotoButton> button)
    {
        var input = button.FindComponent<InputFile>().Instance;
        return button.InvokeAsync(() => input.OnChange.InvokeAsync(new InputFileChangeEventArgs([new Photo()])));
    }

    [TestMethod]
    public async Task APhotoTheHostRecognisesRaisesItsSearchText()
    {
        var host = new Host(true, HttpStatusCode.OK, "{\"query\":\"The Hobbit\",\"message\":null}");
        await using var context = Context(host);
        string? query = null;
        var button = context.Render<CoverPhotoButton>(parameters => parameters.Add(p => p.OnIdentified, text => query = text));

        Choose(button);

        button.WaitForAssertion(() => Assert.AreEqual("The Hobbit", query));
        Assert.AreEqual("image/jpeg", host.PostedTypes.Single());
        Assert.IsEmpty(button.FindAll(".cover-photo-message"));
    }

    [TestMethod]
    public async Task TheButtonIsReadyAgainWhileTheSearchItStartedStillRuns()
    {
        await using var context = Context(new Host(true, HttpStatusCode.OK, "{\"query\":\"The Hobbit\",\"message\":null}"));
        var search = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = false;
        var button = context.Render<CoverPhotoButton>(parameters => parameters.Add(p => p.OnIdentified, _ => { started = true; return search.Task; }));

        var choosing = StartChoosing(button);
        try
        {
            button.WaitForAssertion(() => Assert.IsTrue(started));
            button.WaitForAssertion(() => Assert.IsFalse(button.Find(".cover-photo-button").HasAttribute("disabled")));
        }
        finally
        {
            search.SetResult();
        }

        await choosing.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK, "{\"query\":null,\"message\":\"Nothing matched.\"}", "Nothing matched.")]
    [DataRow(HttpStatusCode.ServiceUnavailable, "{\"query\":null,\"message\":\"Not right now.\"}", "Not right now.")]
    [DataRow(HttpStatusCode.TooManyRequests, "", "a lot of photos")]
    [DataRow(HttpStatusCode.NotFound, "", "couldn't be read")]
    public async Task AnythingElseSaysWhyAndSearchesNothing(HttpStatusCode status, string body, string expected)
    {
        await using var context = Context(new Host(true, status, body));
        var raised = false;
        var button = context.Render<CoverPhotoButton>(parameters => parameters.Add(p => p.OnIdentified, _ => raised = true));

        Choose(button);

        button.WaitForAssertion(() => StringAssert.Contains(button.Find(".cover-photo-message").TextContent, expected));
        Assert.IsFalse(raised);
    }

    [TestMethod]
    public async Task APictureTheBrowserCannotOpenIsNeverSent()
    {
        var host = new Host(true, HttpStatusCode.OK, "{}");
        await using var context = Context(host, shrink: _ => throw new IOException("cannot decode"));
        var button = context.Render<CoverPhotoButton>();

        Choose(button);

        button.WaitForAssertion(() => StringAssert.Contains(button.Find(".cover-photo-message").TextContent, "couldn't open"));
        Assert.IsEmpty(host.PostedTypes);
    }

    [TestMethod]
    public async Task ATypedSearchDropsAPhotoStillBeingRead()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new Host(true, HttpStatusCode.OK, "{\"query\":\"The Hobbit\",\"message\":null}") { Hold = hold };
        await using var context = Context(host);
        var raised = false;
        var button = context.Render<CoverPhotoButton>(parameters => parameters.Add(p => p.OnIdentified, _ => raised = true));
        var choosing = StartChoosing(button);
        try
        {
            button.WaitForAssertion(() => Assert.HasCount(1, host.PostedTypes));
            await button.InvokeAsync(button.Instance.Cancel);
        }
        finally
        {
            hold.TrySetResult();
        }

        await choosing.WaitAsync(TimeSpan.FromSeconds(10));

        button.WaitForAssertion(() => StringAssert.Contains(button.Find(".cover-photo-button").TextContent, "Use a cover photo"));
        Assert.IsFalse(raised);
        Assert.IsEmpty(button.FindAll(".cover-photo-message"));
    }

    [TestMethod]
    public async Task WhenItIsNotSetUpMembersSeeNothingAndAdministratorsSeeWhereToTurnItOn()
    {
        await using var member = Context(new Host(false, HttpStatusCode.OK, "{}"));
        await using var admin = Context(new Host(false, HttpStatusCode.OK, "{}"), admin: true);

        var hidden = member.Render<CoverPhotoButton>();
        var pointer = admin.Render<CoverPhotoButton>();

        pointer.WaitForAssertion(() => Assert.AreEqual("admin/model-gateway", pointer.Find(".cover-photo-setup a").GetAttribute("href")));
        Assert.IsEmpty(hidden.FindAll("button"));
        Assert.IsEmpty(hidden.FindAll(".cover-photo-setup"));
    }
}
