using System.Collections.Concurrent;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Web.Tests.Harness;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The Needs attention surfaces in a real browser against local fixtures only: Tasks, the filtered queue and the
/// request page agree, and a request that is merely waiting is not counted. No provider or acquisition service is
/// contacted; the "source" is the in-process fake the endpoint tests use.
/// </summary>
[TestClass]
[TestCategory("Release")]
public sealed class NeedsAttentionBrowserTests
{
    private static ProviderCandidateAcquisition Offer(ProviderCandidateAvailability availability, string reason) =>
        new(true, availability, reason, new ProviderCost(ProviderCostState.Incurred, "Counts against an allowance.", 4096,
            new DateTimeOffset(2026, 11, 30, 14, 5, 0, TimeSpan.Zero)));

    [TestMethod]
    public async Task TasksQueueAndRequestAgreeOnWhatNeedsAnAdministrator()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_ATTENTION_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_ATTENTION_BROWSER_TESTS=1 for the isolated Needs attention browser regression.");
        var shots = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_ATTENTION_SCREENSHOT_DIR");

        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var client = new WaitingRecheckClient
        {
            Script = search => search.Fallback && search.Work.Title.Contains("Hobbit", StringComparison.OrdinalIgnoreCase)
                ?
                [
                    WaitingRecheckClient.Identifier("copy-1", search) with { Acquisition = Offer(ProviderCandidateAvailability.Conditional, "Needs approval.") },
                    WaitingRecheckClient.Identifier("copy-2", search) with { Acquisition = Offer(ProviderCandidateAvailability.Available, "Needs approval.") },
                    WaitingRecheckClient.Identifier("copy-3", search) with { Acquisition = Offer(ProviderCandidateAvailability.Blocked, "Excluded by this source's policy.") }
                ]
                : []
        };
        await using var original = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(client);
        });
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var api = factory.CreateClient();
        await api.PostAsJsonAsync("/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest
        {
            Email = FamilyLibrarianAppFactory.AdminEmail,
            Password = FamilyLibrarianAppFactory.AdminPassword
        });
        api.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(api));

        var created = await api.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("waiting-source", "Waiting Source", "http://fake-waiting.test"));
        var provider = await created.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        (await api.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider!.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        client.Features = ["fallback-search", "approval-control"];
        (await api.PostAsync($"/api/v1/admin/external-providers/{provider.Id}/test", null)).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
            new SetExternalProviderFallbackSearchRequest(true, 60))).EnsureSuccessStatusCode();

        async Task<BookRequestResponse> RequestAsync(string slug)
        {
            var resolve = await api.PostAsync($"/api/v1/catalog/candidates/demo/{slug}/resolve", content: null);
            var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
            var response = await api.PostAsJsonAsync(
                "/api/v1/requests/", new CreateBookRequestRequest(work!.Id, ["Ebook"], null, false, false));
            return (await response.Content.ReadFromJsonAsync<BookRequestResponse>())!;
        }

        var approval = await RequestAsync("the-hobbit");
        var waiting = await RequestAsync("a-wrinkle-in-time");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var then = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(61);
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await database.BookRequests.ExecuteUpdateAsync(set => set.SetProperty(request => request.RequestedAtUtc, then));
            await database.Set<RequestStatusHistory>().ExecuteUpdateAsync(set => set.SetProperty(entry => entry.OccurredAtUtc, then));
            await scope.ServiceProvider.GetRequiredService<FamilyLibrarian.Application.Acquisition.SupervisedSearchService>()
                .ProcessDueAsync(CancellationToken.None);
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);
        var baseAddress = api.BaseAddress!;
        await page.GotoAsync(new Uri(baseAddress, "/login").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminEmail);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminPassword);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/");

        async Task ShotAsync(string name)
        {
            if (!string.IsNullOrEmpty(shots))
                await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png"), FullPage = true });
        }

        // Tasks: one format needs approval; the request that is only waiting is not counted.
        await page.GotoAsync(new Uri(baseAddress, "/admin/tasks").ToString());
        var section = page.Locator("#tasks-attention");
        await Assertions.Expect(section).ToBeVisibleAsync();
        await Assertions.Expect(section.Locator("[data-attention-reason='Approval']")).ToHaveCountAsync(1);
        await Assertions.Expect(section.GetByText("2 copies found", new() { Exact = false })).ToBeVisibleAsync();
        await Assertions.Expect(section.GetByText("blocked by policy", new() { Exact = false })).ToBeVisibleAsync();
        await Assertions.Expect(section.GetByRole(AriaRole.Link, new() { Name = "Review candidates" })).ToHaveAttributeAsync(
            "href", new System.Text.RegularExpressions.Regex($"admin/requests/{approval.Id}#supervised-copies$"));
        await ShotAsync("tasks");
        await section.GetByRole(AriaRole.Link, new() { Name = "Review candidates" }).ClickAsync();
        var candidates = page.Locator("#supervised-copies");
        await Assertions.Expect(candidates.GetByText("Copies that need your approval")).ToBeVisibleAsync();
        await Assertions.Expect(candidates.GetByText("Cost read", new() { Exact = false }).First).ToBeVisibleAsync();

        // Queue: the Needs attention filter lists the same single request, and reason filters agree.
        await page.GotoAsync(new Uri(baseAddress, "/admin/requests?attention=Approval").ToString());
        await Assertions.Expect(page.Locator("[data-attention-reason='Approval']")).ToHaveCountAsync(1);
        Assert.AreEqual(0, await page.GetByText("A Wrinkle in Time").CountAsync(), "A merely waiting request is not Needs attention.");
        Assert.AreEqual(0, await page.GetByText("Awaiting next check").CountAsync(),
            "A request with an approvable copy must not also read Awaiting next check.");
        await ShotAsync("queue-approval");
        await page.GotoAsync(new Uri(baseAddress, "/admin/requests").ToString());
        await Assertions.Expect(page.GetByText("A Wrinkle in Time").First).ToBeVisibleAsync();
        await ShotAsync("queue-all");

        // Request page: same reason, no button pointing at itself.
        await page.GotoAsync(new Uri(baseAddress, $"/admin/requests/{approval.Id}").ToString());
        await Assertions.Expect(page.Locator("[data-attention-reason='Approval']")).ToBeVisibleAsync();
        await ShotAsync("request");
        await page.GotoAsync(new Uri(baseAddress, $"/admin/requests/{waiting.Id}").ToString());
        await Assertions.Expect(page.Locator("[data-attention-reason]")).ToHaveCountAsync(0);

        // Phone width: no horizontal overflow on Tasks.
        await page.SetViewportSizeAsync(390, 844);
        await page.GotoAsync(new Uri(baseAddress, "/admin/tasks").ToString());
        await Assertions.Expect(page.Locator("#tasks-attention")).ToBeVisibleAsync();
        Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"), "Tasks must fit a phone viewport.");
        await ShotAsync("tasks-phone");
        Assert.IsTrue(errors.IsEmpty, string.Join(Environment.NewLine, errors));
    }
}
