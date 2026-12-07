using System.Net;
using FamilyLibrarian.Web.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Web.Tests;

[TestClass]
public sealed class ProviderBrowserNetworkTests
{
    [TestMethod]
    [DataRow("198.51.100.16", "192.0.2.4", true)]
    [DataRow("198.51.100.16", "2001:db8:1::abcd", true)]
    [DataRow("198.51.100.16", "2001:db8:2::abcd", false)]
    [DataRow("198.51.100.16", "::ffff:192.0.2.4", true)]
    [DataRow("198.51.100.16", null, false)]
    [DataRow("198.51.100.16", "unparseable", false)]
    [DataRow("198.51.100.16", "192.0.2.4, 198.51.100.17", false)]
    [DataRow("198.51.100.16", "198.51.100.16", false)]
    [DataRow("198.51.100.18", "192.0.2.4", false)]
    [DataRow("192.0.2.4", "192.0.2.4", false)]
    [DataRow("192.0.2.4", null, true)]
    [DataRow("::ffff:192.0.2.4", null, true)]
    [DataRow("192.0.3.4", null, false)]
    public async Task OnlyATrustedDirectAddressOrOneVerifiedProxyHopIsAccepted(
        string peer, string? forwardedFor, bool trusted)
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        };
        options.KnownProxies.Add(IPAddress.Parse("198.51.100.16"));
        Assert.IsTrue(ProviderBrowserNetwork.TryParseNetworks("192.0.2.0/24\n2001:db8:1::/48\n198.51.100.16/32", out var networks));
        app.CaptureProviderBrowserAddress(options);
        app.UseForwardedHeaders(options);
        app.Run(context =>
        {
            Assert.AreEqual(trusted, ProviderBrowserNetwork.IsTrusted(context, networks));
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext { RequestServices = services };
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        if (peer == "198.51.100.16") context.Request.Headers["X-Real-IP"] = "192.0.2.4";
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        await app.Build()(context);
    }

    [TestMethod]
    [DataRow("https://example.test/records/", true)]
    [DataRow("http://[2001:db8::4]:8080/admin/records/", true)]
    [DataRow("https://example.test/", false)]
    [DataRow("https://example.test/records", false)]
    [DataRow("https://example.test/download/", false)]
    [DataRow("https://example.test/login/../records/", false)]
    [DataRow("https://example.test/records/%2e/", false)]
    [DataRow("https://example.test/records/?target=elsewhere", false)]
    [DataRow("https://example.test@other.test/records/", false)]
    [DataRow("//example.test/records/", false)]
    public void OnlyAnExplicitInformationalPrefixCanBeSaved(string value, bool accepted) =>
        Assert.AreEqual(accepted, ProviderBrowserLinks.TryNormalizeInspectionBase(value, out _));
}
