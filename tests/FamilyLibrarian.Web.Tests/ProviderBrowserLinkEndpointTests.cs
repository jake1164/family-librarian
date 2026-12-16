using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Endpoints;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Web.Tests;

[TestClass]
public sealed class ProviderBrowserLinkEndpointTests
{
    private const string ProviderId = "restricted-example";
    private const string Settings = "/api/v1/admin/external-providers/browser-links";
    private const string Destination = "https://source.example.test/records/first";

    [TestMethod]
    public async Task SavedLinksAreProjectedAndOpeningRechecksTheNetworkAndExactDestination()
    {
        var first = NoAcceptableCopyScenario.Result("first", "The Hobbit", null) with
        {
            InspectionUri = new Uri(Destination),
            SourceSummary = $"Open [this record]({Destination})"
        };
        var second = first with
        {
            ProviderReference = "second",
            Work = first.Work with { Title = "The Hobbit: Illustrated Edition" },
            InspectionUri = new Uri("https://source.example.test.other.test/records/second")
        };
        var providerClient = new VariantSearchProviderClient(_ => [first, second]);
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await VariantScenario.RunAsync(fixture, providerClient, ProviderId,
            configureServices: services => services.AddSingleton<IStartupFilter, TestConnectionAddress>(),
            afterwards: async (factory, admin, request) =>
            {
                var path = $"/api/v1/admin/requests/{request.Id:D}";
                var providers = (await admin.GetFromJsonAsync<ExternalProviderResponse[]>("/api/v1/admin/external-providers/"))!;
                var id = providers.Single(row => row.ProviderId == ProviderId).Id;

                var legacy = await admin.GetFromJsonAsync<AdminBookRequestResponse>(path);
                Assert.AreEqual(Destination, legacy!.ReviewCandidates!.Single(row => row.ProviderResultId == "first").InspectionUri);

                using var saveRule = await admin.PutAsJsonAsync($"{Settings}/{id:D}",
                    new ProviderBrowserLinkRule(id, true, "https://source.example.test/records/"));
                Assert.AreEqual(HttpStatusCode.NoContent, saveRule.StatusCode);
                using var invalid = await admin.PutAsJsonAsync($"{Settings}/networks",
                    new ProviderBrowserNetworksRequest("192.0.2.45/24"));
                Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
                using var saveNet = await admin.PutAsJsonAsync($"{Settings}/networks",
                    new ProviderBrowserNetworksRequest("192.0.2.0/24\n2001:db8::/32"));
                Assert.AreEqual(HttpStatusCode.NoContent, saveNet.StatusCode);

                using var remoteResponse = await admin.GetAsync(path);
                var remoteBody = await remoteResponse.Content.ReadAsStringAsync();
                Assert.IsFalse(remoteBody.Contains("source.example.test", StringComparison.Ordinal));
                Assert.IsTrue(remoteResponse.Headers.CacheControl!.NoStore);
                var remote = (await remoteResponse.Content.ReadFromJsonAsync<AdminBookRequestResponse>())!;
                var remoteFirst = remote.ReviewCandidates!.Single(row => row.ProviderResultId == "first");
                Assert.IsTrue(remoteFirst.InspectionRestricted);
                Assert.IsNull(remoteFirst.InspectionUri);

                admin.DefaultRequestHeaders.Add(TestConnectionAddress.AddressHeader, "192.0.2.25");
                var home = (await admin.GetFromJsonAsync<AdminBookRequestResponse>(path))!;
                var homeFirst = home.ReviewCandidates!.Single(row => row.ProviderResultId == "first");
                Assert.IsNotNull(homeFirst.InspectionUri);
                StringAssert.StartsWith(homeFirst.InspectionUri, "api/v1/admin/requests/");
                Assert.IsNull(home.ReviewCandidates!.Single(row => row.ProviderResultId == "second").InspectionUri);
                using var redirect = await admin.GetAsync(homeFirst.InspectionUri);
                Assert.AreEqual(HttpStatusCode.Redirect, redirect.StatusCode);
                Assert.AreEqual(Destination, redirect.Headers.Location?.AbsoluteUri);
                Assert.IsTrue(redirect.Headers.CacheControl!.NoStore);
                Assert.AreEqual("no-referrer", redirect.Headers.GetValues("Referrer-Policy").Single());

                admin.DefaultRequestHeaders.Remove(TestConnectionAddress.AddressHeader);
                using var staleClick = await admin.GetAsync(homeFirst.InspectionUri);
                Assert.AreEqual(HttpStatusCode.NotFound, staleClick.StatusCode);
                Assert.IsNull(staleClick.Headers.Location);
                Assert.IsTrue(staleClick.Headers.CacheControl!.NoStore);

                using var spoof = new HttpRequestMessage(HttpMethod.Get, homeFirst.InspectionUri);
                spoof.Headers.TryAddWithoutValidation("X-Forwarded-For", "192.0.2.25");
                using var deniedSpoof = await admin.SendAsync(spoof);
                Assert.AreEqual(HttpStatusCode.NotFound, deniedSpoof.StatusCode);

                using var otherRequest = await admin.GetAsync(
                    ProviderBrowserLinkEndpoints.ReviewPath(Guid.NewGuid(), homeFirst.CandidateId));
                Assert.AreEqual(HttpStatusCode.NotFound, otherRequest.StatusCode);

                using var anonymous = factory.CreateClient(new() { AllowAutoRedirect = false });
                using var deniedAnonymous = await anonymous.GetAsync(homeFirst.InspectionUri);
                Assert.AreEqual(HttpStatusCode.Unauthorized, deniedAnonymous.StatusCode);
                using var user = await fixture.CreateUserClientAsync();
                using var deniedMember = await user.GetAsync(homeFirst.InspectionUri);
                Assert.AreEqual(HttpStatusCode.Forbidden, deniedMember.StatusCode);
            });
        Assert.IsEmpty(providerClient.SubmittedCandidates);
    }

    [TestMethod]
    public async Task HomeConnectionTrustIsOffUntilTurnedOnAndThenFollowsTheReportedAddress()
    {
        var result = NoAcceptableCopyScenario.Result("first", "The Hobbit", null) with
        {
            InspectionUri = new Uri(Destination)
        };
        var providerClient = new VariantSearchProviderClient(_ => [result])
        {
            Accounts = new([new ProviderAccount(
                "acct-1", "Example account", ["Example source"], 0, true,
                new ProviderAccountObservation(ProviderAccountObservationState.Current),
                new ProviderAccountFacts(HomeAddress: "203.0.113.9"), null)], 0, true)
        };
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await VariantScenario.RunAsync(fixture, providerClient, ProviderId,
            configureServices: services => services.AddSingleton<IStartupFilter, TestConnectionAddress>()
                .AddSingleton<ServerGateways, TestGateway>(),
            afterwards: async (_, admin, request) =>
            {
                var path = $"/api/v1/admin/requests/{request.Id:D}";
                var providers = (await admin.GetFromJsonAsync<ExternalProviderResponse[]>("/api/v1/admin/external-providers/"))!;
                var id = providers.Single(row => row.ProviderId == ProviderId).Id;
                (await admin.PutAsJsonAsync($"{Settings}/{id:D}",
                    new ProviderBrowserLinkRule(id, true, "https://source.example.test/records/"))).EnsureSuccessStatusCode();
                // Declared only now: the scenario reads any earlier feature as a source to search for supervised copies.
                providerClient.Features = ["account-readiness"];
                (await admin.PostAsync($"/api/v1/admin/external-providers/{id:D}/test", null)).EnsureSuccessStatusCode();

                async Task<(ProviderBrowserStatusResponse Browser, bool Opens)> FromAsync(string address)
                {
                    admin.DefaultRequestHeaders.Remove(TestConnectionAddress.AddressHeader);
                    admin.DefaultRequestHeaders.Add(TestConnectionAddress.AddressHeader, address);
                    var settings = (await admin.GetFromJsonAsync<ProviderBrowserLinkRulesResponse>(Settings))!;
                    var view = (await admin.GetFromJsonAsync<AdminBookRequestResponse>(path))!;
                    return (settings.Browser!, view.ReviewCandidates!.Single().InspectionUri is not null);
                }

                foreach (var address in (string[])["192.168.1.20", "203.0.113.9"])
                {
                    var (browser, opens) = await FromAsync(address);
                    Assert.AreEqual(("NotTrusted", false), (browser.Reason, opens), address);
                }

                using var saved = await admin.PutAsJsonAsync($"{Settings}/home-connection", new ProviderHomeConnectionRequest(true));
                Assert.AreEqual(HttpStatusCode.NoContent, saved.StatusCode);

                foreach (var (address, reason, opens) in new[]
                         {
                             ("192.168.1.20", "LocalNetwork", true), ("fd00::20", "LocalNetwork", true),
                             ("203.0.113.9", "HomeAddress", true), ("203.0.113.10", "NotTrusted", false),
                             // Docker can deliver every visitor, outside ones included, from the container's gateway.
                             (TestGateway.Address, "SharedGateway", false)
                         })
                {
                    var seen = await FromAsync(address);
                    Assert.AreEqual((reason, address, opens), (seen.Browser.Reason, seen.Browser.Address, seen.Opens), address);
                }

                var shown = (await admin.GetFromJsonAsync<ProviderBrowserLinkRulesResponse>(Settings))!;
                Assert.IsTrue(shown.TrustHomeConnection);
                Assert.AreEqual("203.0.113.9", shown.HomeAddresses!.Single().Address);

                // An administrator who knows better can still list it.
                (await admin.PutAsJsonAsync($"{Settings}/networks",
                    new ProviderBrowserNetworksRequest($"{TestGateway.Address}/32"))).EnsureSuccessStatusCode();
                Assert.AreEqual("ListedNetwork", (await FromAsync(TestGateway.Address)).Browser.Reason);

                using var user = await fixture.CreateUserClientAsync();
                using var denied = await user.PutAsJsonAsync($"{Settings}/home-connection", new ProviderHomeConnectionRequest(false));
                Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
            });
    }

    private sealed class TestGateway : ServerGateways
    {
        internal const string Address = "172.18.0.1";

        internal override bool MayBe(IPAddress address) => address.Equals(IPAddress.Parse(Address));
    }

    private sealed class TestConnectionAddress : IStartupFilter
    {
        internal const string AddressHeader = "X-Example-Connection";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, runNext) =>
            {
                context.Connection.RemoteIpAddress =
                    IPAddress.TryParse(context.Request.Headers[AddressHeader].ToString(), out var address)
                        ? address
                        : IPAddress.Parse("198.51.100.4");
                await runNext(context);
            });
            next(app);
        };
    }
}
