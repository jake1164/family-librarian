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
    [DataRow("POST", "test-ingest-write")]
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

    [TestMethod]
    public async Task OnlyTheExplicitWriteRouteWritesAndItsResultAppearsSeparatelyInTheReadinessList()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var tester = new RecordingTester();
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<ICwaConnectionTester>();
            services.AddSingleton<ICwaConnectionTester>(tester);
        });
        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        { Email = FamilyLibrarianAppFactory.AdminEmail, Password = FamilyLibrarianAppFactory.AdminPassword });
        Assert.AreEqual(HttpStatusCode.NoContent, login.StatusCode);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        const string root = "/api/v1/admin/publishing/cwa";
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/connection", new SetCwaConnectionRequest("https://books.example.test", null))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/ingest",
            new SetCwaIngestRequest("Local", "/fixture/ingest", null, null, null, null, "PrivateKey", null, null, null, null))).StatusCode);

        // Everything that runs by itself, or from an ordinary Test button, is read-only.
        foreach (var route in new[] { "test", "check-ingest", "check-opds" })
        {
            var response = await client.PostAsync($"{root}/{route}", null);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, route);
        }
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/enabled", new SetPublishingEnabledRequest(true))).StatusCode);
        var formTest = await client.PostAsJsonAsync($"{root}/test-ingest",
            new TestCwaIngestRequest("Local", "/fixture/ingest", null, null, null, null, "PrivateKey", null, null, null, null));
        var formChecks = (await formTest.Content.ReadFromJsonAsync<PublishingConnectionTestResponse>())!.Checks!;
        Assert.IsFalse(tester.Targets.Contains(CwaConnectionTestTarget.IngestWriteProbe), string.Join(", ", tester.Targets));
        Assert.AreEqual("Unverified", formChecks.Single(check => check.Capability == "Write permission").Result);

        var before = (await client.GetFromJsonAsync<CwaSettingsResponse>($"{root}/"))!;
        var writeBefore = before.Readiness!.Single(check => check.Capability == "Write permission");
        Assert.AreEqual("Unverified", writeBefore.Result, "Read-only checks have run, so permission is unverified rather than passed.");
        Assert.AreEqual("NotChecked", before.Readiness!.Single(check => check.Capability == "Publishing").Result);

        var probe = await client.PostAsync($"{root}/test-ingest-write", null);
        Assert.AreEqual(HttpStatusCode.OK, probe.StatusCode);
        var probeBody = (await probe.Content.ReadFromJsonAsync<PublishingConnectionTestResponse>())!;
        Assert.IsTrue(probeBody.Succeeded);
        Assert.AreEqual("Passed", probeBody.Checks!.Single(check => check.Capability == "Write permission").Result);
        Assert.AreEqual(1, tester.Targets.Count(target => target == CwaConnectionTestTarget.IngestWriteProbe));

        var after = (await client.GetFromJsonAsync<CwaSettingsResponse>($"{root}/"))!;
        Assert.AreEqual("Passed", after.Readiness!.Single(check => check.Capability == "Write permission").Result);
        Assert.AreEqual("NotChecked", after.Readiness!.Single(check => check.Capability == "Publishing").Result,
            "A passing write probe is not a publish.");
        Assert.AreEqual(1, tester.Targets.Count(target => target == CwaConnectionTestTarget.IngestWriteProbe),
            "Reading the settings must not probe.");

        // Editing the ingest settings forgets the result for the old folder.
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/ingest",
            new SetCwaIngestRequest("Local", "/fixture/other", null, null, null, null, "PrivateKey", null, null, null, null))).StatusCode);
        var edited = (await client.GetFromJsonAsync<CwaSettingsResponse>($"{root}/"))!;
        Assert.AreEqual("NotChecked", edited.Readiness!.Single(check => check.Capability == "Write permission").Result);
    }

    [TestMethod]
    public async Task APassedWriteProbeWithAnUnconfirmedCleanupKeepsItsWarningAcrossReloadsAndNeverClaimsRemoval()
    {
        const string warning = "The temporary probe file may still be in the ingest folder: /fixture/ingest/.family-librarian-probe-1.tmp.";
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var tester = new RecordingTester { CleanupWarning = warning };
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<ICwaConnectionTester>();
            services.AddSingleton<ICwaConnectionTester>(tester);
        });
        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        { Email = FamilyLibrarianAppFactory.AdminEmail, Password = FamilyLibrarianAppFactory.AdminPassword });
        Assert.AreEqual(HttpStatusCode.NoContent, login.StatusCode);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        const string root = "/api/v1/admin/publishing/cwa";
        Assert.AreEqual(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/ingest",
            new SetCwaIngestRequest("Local", "/fixture/ingest", null, null, null, null, "PrivateKey", null, null, null, null))).StatusCode);

        var probe = await client.PostAsync($"{root}/test-ingest-write", null);

        Assert.AreEqual(HttpStatusCode.OK, probe.StatusCode);
        var immediate = (await probe.Content.ReadFromJsonAsync<PublishingConnectionTestResponse>())!.Checks!.Single(check => check.Capability == "Write permission");
        var reloaded = (await client.GetFromJsonAsync<CwaSettingsResponse>($"{root}/"))!.Readiness!.Single(check => check.Capability == "Write permission");
        foreach (var row in new[] { immediate, reloaded })
        {
            Assert.AreEqual("Passed", row.Result, "The folder accepted the file, so deletion trouble is not missing write permission.");
            StringAssert.Contains(row.Detail, warning);
            StringAssert.DoesNotMatch(row.Detail, new System.Text.RegularExpressions.Regex("then removed|was removed"));
        }
    }

    private sealed class RecordingTester : ICwaConnectionTester
    {
        public string? CleanupWarning { get; init; }

        public List<CwaConnectionTestTarget> Targets { get; } = [];

        public Task<ConnectionTestOutcome> TestAsync(
            CwaSettings settings, CwaConnectionTestTarget target, CancellationToken cancellationToken)
        {
            lock (Targets)
            {
                Targets.Add(target);
            }

            var write = target == CwaConnectionTestTarget.IngestWriteProbe
                ? PublishingCheckResult.Passed : PublishingCheckResult.Unverified;
            var unconfirmed = target == CwaConnectionTestTarget.IngestWriteProbe ? CleanupWarning : null;
            return Task.FromResult(new ConnectionTestOutcome(unconfirmed is null, "Fixture check passed.",
                Readiness: new PublishingReadiness(
                    PublishingCheckResult.Passed, PublishingCheckResult.Passed, write, UploadCleanupWarning: unconfirmed)));
        }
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
