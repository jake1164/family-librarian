using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

[TestClass]
public sealed class CwaCapabilityEndpointTests
{
    [TestMethod]
    public async Task AStaleCheckCannotRestoreHealthAfterTheConnectionChanges()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var first = fixture.Services.CreateAsyncScope();
        var database = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = new CwaSettings(DateTimeOffset.UtcNow);
        settings.SetSettings(CwaTransportMode.Local, "/ingest", null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, "https://old.example.test", null, "catalog", null, null, DateTimeOffset.UtcNow);
        database.CwaSettings.Add(settings);
        await database.SaveChangesAsync();
        await using var second = fixture.Services.CreateAsyncScope();
        var service = second.ServiceProvider.GetRequiredService<CwaSettingsService>();
        await service.SetConnectionSettingsAsync("https://new.example.test", null, CancellationToken.None);
        settings.RecordCapabilityTest(CwaCapability.Opds, true, "Old server passed.", null, DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => database.SaveChangesAsync());
        database.ChangeTracker.Clear();
        var current = await database.CwaSettings.AsNoTracking().SingleAsync();
        Assert.AreEqual("https://new.example.test", current.OpdsBaseUrl);
        Assert.IsNull(current.OpdsLastTestSucceeded);
    }

    [TestMethod]
    [DataRow("PUT", "connection")]
    [DataRow("PUT", "ingest")]
    [DataRow("PUT", "opds")]
    [DataRow("PUT", "kindle")]
    [DataRow("PUT", "kindle/enabled")]
    [DataRow("POST", "check-ingest")]
    [DataRow("POST", "check-opds")]
    [DataRow("POST", "check-kindle")]
    public async Task CapabilityMutationsRequireAdminAndAntiforgery(string method, string route)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var anonymous = fixture.CreateAnonymousClient();
        using var member = await fixture.CreateUserClientAsync();
        using var admin = await fixture.CreateAdminClientAsync();
        foreach (var (client, expected) in new[] { (anonymous, HttpStatusCode.Unauthorized),
            (member, HttpStatusCode.Forbidden), (admin, HttpStatusCode.BadRequest) })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/admin/publishing/cwa/{route}")
            { Content = JsonContent.Create(new { }) };
            using var response = await client.SendAsync(request);
            Assert.AreEqual(expected, response.StatusCode, route);
        }
    }

    [TestMethod]
    public async Task ScopedSavesKeepCredentialsSeparateAndKindleCanBeDisabledAfterARecordedLoginCheck()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var session = new SetupSessionClient();
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<ICwaEreaderSessionClient>();
            services.AddSingleton<ICwaEreaderSessionClient>(session);
        });
        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        { Email = FamilyLibrarianAppFactory.AdminEmail, Password = FamilyLibrarianAppFactory.AdminPassword });
        Assert.AreEqual(HttpStatusCode.NoContent, login.StatusCode);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        const string root = "/api/v1/admin/publishing/cwa";
        const string password = "private-password-never-echo";
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/connection", new SetCwaConnectionRequest("https://books.example.test", null))).StatusCode);
        var kindle = await client.PutAsJsonAsync($"{root}/kindle", new SetCwaEreaderRequest("delivery-service", password));
        Assert.AreEqual(HttpStatusCode.OK, kindle.StatusCode);
        Assert.IsFalse((await kindle.Content.ReadAsStringAsync()).Contains(password, StringComparison.Ordinal));
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/opds", new SetCwaOpdsRequest("catalog-service", "catalog-password"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/kindle/enabled", new SetPublishingEnabledRequest(true))).StatusCode);
        var status = await client.GetFromJsonAsync<CwaSettingsResponse>($"{root}/");
        Assert.IsNotNull(status);
        Assert.IsTrue(status.IsEreaderDeliveryEnabled);
        Assert.IsFalse(status.IsEnabled);
        Assert.IsNull(status.LocalIngestPath);
        Assert.AreEqual("catalog-service", status.OpdsUsername);
        Assert.AreEqual("delivery-service", status.EreaderServiceAccountUsername);
        Assert.AreEqual(true, status.EreaderHealth!.Succeeded);
        Assert.IsNull(status.IngestHealth!.TestedAtUtc);
        Assert.IsNull(status.OpdsHealth!.TestedAtUtc);
        Assert.AreEqual(0, session.Sends);

        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/kindle/enabled", new SetPublishingEnabledRequest(false))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CwaSettings.AsNoTracking().SingleAsync();
        Assert.IsFalse(saved.IsEreaderDeliveryEnabled);
        Assert.IsTrue(saved.HasEreaderServiceAccountPassword);
        Assert.AreNotEqual(password, saved.ProtectedEreaderServiceAccountPassword);
        Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<AppDbContext>().DeliveryAttempts.CountAsync());
    }

    internal sealed class SetupSessionClient : ICwaEreaderSessionClient
    {
        public int Sends { get; private set; }
        public Task<CwaEreaderLoginResult> TestLoginAsync(CwaSettings settings, string serviceAccountUsername,
            string serviceAccountPassword, CancellationToken cancellationToken) => Task.FromResult(new CwaEreaderLoginResult(true, "Signed in."));
        public Task<CwaEreaderSendResult> SendSelectedAsync(CwaSettings settings, string serviceAccountUsername,
            string serviceAccountPassword, string cwaBookId, string bookFormat, bool convert, string recipientEmail, CancellationToken cancellationToken)
        {
            Sends++;
            throw new InvalidOperationException("Setup checks must never send a book.");
        }
    }
}
