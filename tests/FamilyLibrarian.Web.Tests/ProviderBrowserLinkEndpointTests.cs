using System.Net;
using System.Net.Http.Json;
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
