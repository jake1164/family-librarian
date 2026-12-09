using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Contracts.Accounts;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Delivery;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>Several Kindles per account, and deleting them, as the owner and as an administrator.</summary>
[TestClass]
public sealed class KindleEndpointTests
{
    private const string Mine = "/api/v1/me/delivery/kindle";

    [TestMethod]
    public async Task AUserAddsSeveralKindlesChoosesDefaultsAndDeletesOne()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var factory = WithDeliveryService(fixture);
        using var user = await SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);
        using var admin = await SignInAsync(factory, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);

        var bedside = await AddAsync(user, Mine, new AddKindleRequest("Bedside", "bedside@kindle.example", true));
        var phone = await AddAsync(user, Mine, new AddKindleRequest("Phone", "phone@kindle.example", true));
        var duplicate = await user.PostAsJsonAsync(Mine, new AddKindleRequest(null, "PHONE@kindle.example", true));
        Assert.AreEqual(HttpStatusCode.BadRequest, duplicate.StatusCode);

        var notDefault = await user.PutAsJsonAsync(
            $"{Mine}/{phone.Id}/default", new SetKindleSendByDefaultRequest(false, phone.Version));
        Assert.AreEqual(HttpStatusCode.OK, notDefault.StatusCode);
        var saved = (await user.GetFromJsonAsync<DeliveryTargetResponse[]>(Mine))!;
        Assert.HasCount(2, saved);
        Assert.IsTrue(saved.Single(kindle => kindle.Id == bedside.Id).SendByDefault);
        phone = saved.Single(kindle => kindle.Id == phone.Id);
        Assert.IsFalse(phone.SendByDefault);

        // Someone else, even an administrator, cannot reach it through the personal routes.
        var someoneElse = await admin.DeleteAsync($"{Mine}/{phone.Id}?expectedVersion={phone.Version}");
        Assert.AreEqual(HttpStatusCode.NotFound, someoneElse.StatusCode);

        var stale = await user.DeleteAsync($"{Mine}/{phone.Id}?expectedVersion={phone.Version + 1}");
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        var deleted = await user.DeleteAsync($"{Mine}/{phone.Id}?expectedVersion={phone.Version}");
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.AreEqual(bedside.Id, (await user.GetFromJsonAsync<DeliveryTargetResponse[]>(Mine))!.Single().Id);

        await using var scope = factory.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().DeliveryTargets
            .AsNoTracking().SingleAsync(target => target.Id == phone.Id);
        Assert.AreEqual(string.Empty, row.Address, "Deleting must not keep the address.");
        Assert.IsNotNull(row.DeletedAtUtc);
    }

    [TestMethod]
    public async Task OnlyAnAdministratorManagesAnotherAccountsKindles()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var factory = WithDeliveryService(fixture);
        using var user = await SignInAsync(factory, WebTestFixture.UserEmail, WebTestFixture.UserPassword);
        using var admin = await SignInAsync(factory, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        var userId = (await ReaderAccountAsync(admin)).Id;
        var path = $"/api/v1/admin/accounts/{userId}/delivery/kindle";

        var first = await AddAsync(admin, path, new AdminAddKindleRequest(null, "first@kindle.example"));
        await AddAsync(admin, path, new AdminAddKindleRequest("Tablet", "tablet@kindle.example"));
        var listed = (await ReaderAccountAsync(admin)).Kindles;
        Assert.HasCount(2, listed);

        var refused = await user.DeleteAsync($"{path}/{first.Id}?expectedVersion={first.Version}");
        Assert.AreEqual(HttpStatusCode.Forbidden, refused.StatusCode);

        var deleted = await admin.DeleteAsync($"{path}/{first.Id}?expectedVersion={first.Version}");
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.AreEqual("Tablet", (await ReaderAccountAsync(admin)).Kindles.Single().Name);
        Assert.AreEqual("Tablet", (await user.GetFromJsonAsync<DeliveryTargetResponse[]>(Mine))!.Single().Name);
    }

    [TestMethod]
    public async Task DeletingNeedsASessionAndAnAntiforgeryToken()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var anonymous = fixture.CreateAnonymousClient();
        using var withoutToken = await fixture.CreateUserClientAsync();
        var path = $"{Mine}/{Guid.NewGuid()}?expectedVersion=1";

        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await withoutToken.DeleteAsync(path)).StatusCode);
    }

    private static async Task<FamilyAccountResponse> ReaderAccountAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<FamilyAccountListResponse>("/api/v1/admin/accounts/"))!.Accounts
            .Single(account => account.Email == WebTestFixture.UserEmail);

    private static async Task<DeliveryTargetResponse> AddAsync<TRequest>(HttpClient client, string path, TRequest request)
    {
        var response = await client.PostAsJsonAsync(path, request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<DeliveryTargetResponse>())!;
    }

    private static FamilyLibrarianAppFactory WithDeliveryService(WebTestFixture fixture) => new(
        fixture.ConnectionString,
        services =>
        {
            services.RemoveAll<IEbookDeliveryProvider>();
            services.AddSingleton<IEbookDeliveryProvider>(new AvailableDeliveryProvider());
        });

    private static async Task<HttpClient> SignInAsync(FamilyLibrarianAppFactory factory, string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = password });
        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        client.DefaultRequestHeaders.Add(
            AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        return client;
    }

    private sealed class AvailableDeliveryProvider : IEbookDeliveryProvider
    {
        public string Id => "cwa";

        public Task<bool> CanDeliverAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<EbookDeliveryOutcome> DeliverAsync(
            string providerBookId, string bookFormat, bool convert, string recipientEmail,
            CancellationToken cancellationToken) => Task.FromResult(EbookDeliveryOutcome.Delivered("Sent."));

        public Task<ConnectionTestOutcome> TestAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestOutcome(true, "ok"));
    }
}
