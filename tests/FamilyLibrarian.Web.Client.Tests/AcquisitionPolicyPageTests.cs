using System.Net;
using System.Text;
using Bunit;
using FamilyLibrarian.Web.Client.Policy;
using FamilyLibrarian.Web.Client.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>The "Ask me" switch saves when clicked and always shows what the host stored.</summary>
[TestClass]
public sealed class AcquisitionPolicyPageTests
{
    private static BunitContext NewContext(FakeServer server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var http = new HttpClient(server) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new PolicyApiClient(http, new AntiforgeryTokenProvider(http)));
        return context;
    }

    [TestMethod]
    public async Task TurningTheSwitchOffSavesAtOnceWithNoSaveButton()
    {
        var server = new FakeServer();
        await using var context = NewContext(server);
        var cut = context.Render<Pages.Admin.Policy>();
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "the ordinary copy is held"));
        Assert.IsEmpty(cut.FindAll("button"));

        await cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = false });

        cut.WaitForAssertion(() =>
        {
            Assert.IsFalse(cut.Find("input").HasAttribute("checked"));
            StringAssert.Contains(cut.Markup, "without waiting for");
        });
        Assert.HasCount(1, server.Saved);
        StringAssert.Contains(server.Saved[0], "false");
    }

    [TestMethod]
    public async Task ARefusedSaveLeavesTheSwitchAsItWas()
    {
        var server = new FakeServer { Refuse = true };
        await using var context = NewContext(server);
        var cut = context.Render<Pages.Admin.Policy>();
        cut.WaitForAssertion(() => cut.Find("input"));

        await cut.Find("input").ChangeAsync(new ChangeEventArgs { Value = false });

        cut.WaitForAssertion(() =>
        {
            Assert.IsTrue(cut.Find("input").HasAttribute("checked"));
            StringAssert.Contains(cut.Find("[role=alert].mud-alert-text-error, .setting-switch [role=alert]").TextContent, "could not");
        });
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public bool Refuse { get; init; }

        public List<string> Saved { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Put)
            {
                Saved.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Refuse
                    ? Json("""{"error":"Not saved."}""", HttpStatusCode.BadRequest)
                    : Json("""{"defaultProfileId":"example","askWhenRestrictedCopyExists":false}""");
            }

            return path.Contains("antiforgery", StringComparison.OrdinalIgnoreCase)
                ? Json("""{"requestToken":"token","headerName":"X-CSRF-TOKEN"}""")
                : Json("""{"defaultProfileId":"example","askWhenRestrictedCopyExists":true}""");
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
