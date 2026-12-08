// One-shot expected-value arrays in assertions are clearer inline than as static fields; CA1861 targets repeated calls.
#pragma warning disable CA1861
using System.Net;
using System.Net.Http.Json;

using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Catalog;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The host's publishing history endpoint (77-12 / FL-77-02): administrator-only, validated, filtered and paged by the database,
/// separate from the current-work queue that it never trims, and read-only.
/// </summary>
[TestClass]
public sealed class PublishingHistoryEndpointTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task AnOrdinaryUserAndAnAnonymousCallerCannotReadTheHistory()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString);
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var member = await fixture.CreateUserClientAsync();

        Assert.IsTrue((await anonymous.GetAsync("/api/v1/admin/publishing/history")).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await member.GetAsync("/api/v1/admin/publishing/history")).StatusCode);
    }

    [TestMethod]
    [DataRow("destination=Nowhere", "destination")]
    [DataRow("status=Failed", "status")]
    [DataRow("status=Bogus", "status")]
    [DataRow("page=0", "page")]
    [DataRow("page=-3", "page")]
    [DataRow("pageSize=10", "pageSize")]
    [DataRow("pageSize=101", "pageSize")]
    [DataRow("pageSize=0", "pageSize")]
    public async Task AnInvalidFilterOrPageIsRefusedWithTheReasonAndNothingIsLoaded(string query, string field)
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var admin = await fixture.CreateAdminClientAsync();

        var response = await admin.GetAsync($"/api/v1/admin/publishing/history?{query}");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), field);
    }

    [TestMethod]
    public async Task ATitleLongerThanAnyTitleIsRefused()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var admin = await fixture.CreateAdminClientAsync();

        var response = await admin.GetAsync($"/api/v1/admin/publishing/history?title={new string('x', 201)}");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/admin/publishing/history?title={new string('x', 200)}")).StatusCode);
    }

    [TestMethod]
    public async Task HistoryIsPagedFilteredAndCountedByTheHostWhileTheQueueKeepsEveryUnresolvedItem()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IAudiobookshelfConnectionTester>();
            services.AddSingleton<IAudiobookshelfConnectionTester>(new PassingConnectionTester());
        });
        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(admin);
        await ConfigureAudiobookshelfAsync(admin, "https://media.example.test/audiobookshelf");
        await SeedAsync(factory);

        var firstPage = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history");
        Assert.IsNotNull(firstPage);
        Assert.AreEqual(1, firstPage.Page);
        Assert.AreEqual(25, firstPage.PageSize, "The default is 25 per page.");
        Assert.HasCount(25, firstPage.Items);
        Assert.AreEqual(31, firstPage.TotalCount, "30 delivered audiobooks and 1 available ebook; the 2 unresolved are not history.");
        Assert.AreEqual("Book 29", Title(firstPage.Items[0]), "Newest first.");

        var secondPage = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history?page=2");
        Assert.HasCount(6, secondPage!.Items);
        Assert.AreEqual(2, secondPage.Page);
        Assert.HasCount(31, firstPage.Items.Concat(secondPage.Items).Select(Title).Distinct());

        var fifty = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history?pageSize=50");
        Assert.HasCount(31, fifty!.Items);
        var beyond = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history?page=9&pageSize=25");
        Assert.AreEqual(2, beyond!.Page, "A page past the end is the last page.");

        var ebooks = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history?destination=Cwa");
        Assert.AreEqual(1, ebooks!.TotalCount);
        Assert.AreEqual("Cwa", ebooks.Items.Single().Destination);
        Assert.AreEqual("Available", ebooks.Items.Single().LibraryImport!.Status);
        var titled = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history?title=book%202&status=Delivered");
        Assert.AreEqual(11, titled!.TotalCount, "Book 2 and Book 20-29, case-insensitively.");
        var link = firstPage.Items[0].Delivery!.ExternalItemUrl;
        Assert.AreEqual("https://media.example.test/audiobookshelf/item/li_29", link, "A delivered item links through the configured base path.");

        var none = await admin.GetFromJsonAsync<PublishingHistoryResponse>("/api/v1/admin/publishing/history?title=zzz");
        Assert.AreEqual(0, none!.TotalCount);
        Assert.IsEmpty(none.Items);

        var queue = await admin.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        CollectionAssert.AreEquivalent(new[] { "Failed upload", "Held upload" }, queue!.Deliveries.Select(entry => entry.WorkTitle).ToArray());
        CollectionAssert.AreEquivalent(new[] { "Broken import" }, queue.LibraryImports.Select(entry => entry.WorkTitle).ToArray());
        Assert.IsFalse(queue.Deliveries.Any(entry => entry.Status == "Delivered"), "Finished work is in the history, not the current work.");

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.AreEqual(32, await database.Deliveries.CountAsync(), "Reading and paging the history deletes and hides nothing.");
        Assert.AreEqual(2, await database.LibraryImports.CountAsync());
    }

    private static string Title(PublishingHistoryItemResponse item) =>
        item.LibraryImport?.WorkTitle ?? item.Delivery?.WorkTitle ?? item.DeliveryAttempt!.WorkTitle!;

    private static async Task SeedAsync(FamilyLibrarianAppFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await database.Users.SingleAsync(row => row.Email == WebTestFixture.UserEmail);

        for (var index = 0; index < 30; index++)
        {
            var (asset, _) = Audiobook(database, user.Id, $"Book {index}", Start.AddMinutes(index));
            var delivery = new AudiobookshelfDelivery(asset.Id, Start.AddMinutes(index));
            delivery.MarkDelivered($"li_{index}", Start.AddMinutes(index));
            database.Deliveries.Add(delivery);
        }

        var (failedAsset, _) = Audiobook(database, user.Id, "Failed upload", Start.AddDays(-90));
        var failed = new AudiobookshelfDelivery(failedAsset.Id, Start.AddDays(-90));
        failed.MarkFailed("Audiobookshelf refused the upload.", Start.AddDays(-90));
        var (heldAsset, _) = Audiobook(database, user.Id, "Held upload", Start.AddDays(-91));
        var held = new AudiobookshelfDelivery(heldAsset.Id, Start.AddDays(-91));
        held.MarkNeedsReview("The answer was lost.");
        database.Deliveries.AddRange(failed, held);

        var (ebook, _) = Ebook(database, user.Id, "Old ebook", Start.AddDays(-1));
        var available = new LibraryImport(ebook.Id, Start.AddDays(-1));
        available.MarkAvailable("42", Start.AddDays(-1));
        var (brokenAsset, _) = Ebook(database, user.Id, "Broken import", Start.AddDays(-80));
        var broken = new LibraryImport(brokenAsset.Id, Start.AddDays(-80));
        broken.MarkFailed("CWA refused it.", Start.AddDays(-80));
        database.LibraryImports.AddRange(available, broken);

        await database.SaveChangesAsync();
    }

    private static (MediaAsset Asset, RequestFormat Format) Audiobook(AppDbContext database, Guid userId, string title, DateTimeOffset at) =>
        Asset(database, userId, title, at, RequestMediaType.Audiobook, ".m4b", "audio/mp4");

    private static (MediaAsset Asset, RequestFormat Format) Ebook(AppDbContext database, Guid userId, string title, DateTimeOffset at) =>
        Asset(database, userId, title, at, RequestMediaType.Ebook, ".epub", "application/epub+zip");

    private static (MediaAsset Asset, RequestFormat Format) Asset(
        AppDbContext database, Guid userId, string title, DateTimeOffset at, RequestMediaType mediaType, string extension, string mime)
    {
        var work = new Work(title, null, null, null, PublicationStatus.Published, at);
        var request = new BookRequest(userId, work.Id, [mediaType], null, at);
        var format = request.Formats.Single();
        var asset = new MediaAsset(work.Id, null, mediaType, extension, $"book{extension}", $"book{extension}", 100,
            Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), mime, format.Id, null, at);
        database.Works.Add(work);
        database.BookRequests.Add(request);
        database.MediaAssets.Add(asset);
        return (asset, format);
    }

    private static async Task ConfigureAudiobookshelfAsync(HttpClient client, string publicUrl)
    {
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        (await client.PutAsJsonAsync("/api/v1/admin/publishing/audiobookshelf/",
            new SetAudiobookshelfSettingsRequest("https://abs.example.test", publicUrl, "lib-1", "folder-1"))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/api-token", new SetPublishingSecretRequest("a-test-token"))).EnsureSuccessStatusCode();
        (await client.PostAsync("/api/v1/admin/publishing/audiobookshelf/test", null)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/enabled", new SetPublishingEnabledRequest(true))).EnsureSuccessStatusCode();
    }

    private static async Task SignInAsAdminAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = FamilyLibrarianAppFactory.AdminEmail, Password = FamilyLibrarianAppFactory.AdminPassword });
        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>A destination that always connects, so it can be enabled; nothing is contacted.</summary>
    private sealed class PassingConnectionTester : IAudiobookshelfConnectionTester
    {
        public Task<ConnectionTestOutcome> TestAsync(AudiobookshelfSettings settings, CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestOutcome(true, "Connected."));
    }
}
